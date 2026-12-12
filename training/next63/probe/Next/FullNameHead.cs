using System.Text.RegularExpressions;

namespace AgPrivacy.Next;

/// <summary>Extend the Fast v3 primary only for Russian three-word names with a patronymic.</summary>
internal sealed class FullNameHead : IPersonDetector
{
    private static readonly Regex Word = new(@"[\p{L}\p{Nd}_]+(?:[-’'][\p{L}]+)*", RegexOptions.Compiled);
    private static readonly Regex Title = new(@"\A[А-ЯЁ][а-яё]+(?:-[А-ЯЁ][а-яё]+)*\z", RegexOptions.Compiled);
    private static readonly Regex Patronymic = new(@"(?:ович|евич|ьевич|овна|евна|инична|ична|овичу|евичу|овича|евича|овичем|евичем|овной|евной|овне|евне|овну|евну|овны|евны)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly IPersonDetector original;
    private readonly PackedWeights tripleWeights;
    private readonly double cutoff;
    public string Version => NextPersonDetector.WeightedVersion;
    private readonly record struct Candidate(EntitySpan Span, double Margin);

    /// <summary>Load the distilled scorer for Cyrillic triples only.</summary>
    internal FullNameHead(IPersonDetector baseline, PackedWeights weights, double threshold)
    {
        original = baseline;
        tripleWeights = weights;
        cutoff = threshold;
    }

    /// <summary>Use alphabetic words joined by plain whitespace. Never bridge fields, sentences or identifiers.</summary>
    private List<Candidate> Propose(string text)
    {
        var words = Word.Matches(text).Cast<Match>().ToArray();
        var shape = new ShapeFeatures(text, words, null, tripleWeights);
        var ranked = new List<Candidate>();
        for (int i = 0; i + 1 < words.Length; i++)
        {
            if (!Title.IsMatch(words[i].ValueSpan)) continue;
            bool patronymic = Patronymic.IsMatch(words[i].ValueSpan);
            for (int j = i + 1; j <= i + 2 && j < words.Length; j++)
            {
                int prev = words[j - 1].Index + words[j - 1].Length;
                var current = words[j];
                if (!Title.IsMatch(current.ValueSpan) || current.Index == prev ||
                    text.AsSpan(prev, current.Index - prev).Trim(' ').Length != 0) break;
                patronymic |= Patronymic.IsMatch(current.ValueSpan);
                if (j != i + 2 || !patronymic) continue;
                int start = words[i].Index, end = current.Index + current.Length;
                var span = new EntitySpan(start, end - start, "PERSON");
                double margin = shape.Score(span, 0, false, false, -cutoff);
                if (margin >= 0) ranked.Add(new Candidate(span, margin));
            }
        }
        return ranked;
    }

    /// <summary>Retain every previously covered character. Extend a pair only for an apparent patronymic.</summary>
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        var fixedSpans = original.Find(text);
        if (!CandidateGate.Possible(text)) return fixedSpans;
        var ranked = Propose(text);
        if (ranked.Count == 0) return fixedSpans;
        var chosen = new List<EntitySpan>(fixedSpans);
        // Ties follow the order of the source triples, which have distinct start offsets.
        ranked.Sort(static (x, y) => x.Margin == y.Margin ? x.Span.Start.CompareTo(y.Span.Start) : y.Margin.CompareTo(x.Margin));
        foreach (var item in ranked)
        {
            var span = item.Span;
            int a = span.Start, b = a + span.Length;
            bool conflict = false;
            foreach (var s in chosen)
            {
                int end = s.Start + s.Length;
                if (end <= a || s.Start >= b) continue;
                if (s.Start < a || end > b || s.Length == span.Length)
                {
                    conflict = true;
                    break;
                }
            }
            if (conflict) continue;
            chosen.RemoveAll(s => a <= s.Start && s.Start + s.Length <= b);
            chosen.Add(span);
        }
        chosen.Sort((l, r) => l.Start.CompareTo(r.Start));
        return chosen;
    }
}

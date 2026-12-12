using System.Buffers;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;

namespace AgPrivacy.Next;

/// <summary>Vote 1 is Logs, 2 is News, 3 is both, 0 is an uncovered title sequence.</summary>
internal readonly record struct Proposal(EntitySpan Span, int Vote, double Score = 0);

/// <summary>Inference-only correction with the original gap, feature and overlap semantics.</summary>
internal sealed class FastSpan(PersonTreeRouter trees, PersonBranchRouter linear, PackedWeights weights,
    SharedPair pair, SplitRanker ranker, bool gaps = true) : IPersonDetector
{
    public string Version => NextPersonDetector.WeightedVersion;
    private static readonly Regex Words = new(@"\p{L}+(?:[-’']\p{L}+)*", RegexOptions.Compiled);

    /// <summary>Keep both experts' temporary output local until final winner selection.</summary>
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        BranchHits a = default, b = default;
        try
        {
            pair.FindInto(text, ref a, ref b);
            var original = FindCandidates(text, a.AsSpan(), b.AsSpan());
            bool latin = Extended.IsLatinOnly(text);
            if (latin)
            {
                if ((a.Count == 0 && b.Count == 0 && !CandidateGate.TwoCapitals(text)) || !Extended.EnglishCue(text))
                    return original;
            }
            else if (original.Count == 0 || !CandidateGate.Possible(text)) return original;
            var options = SpanModel.Candidates(text, latin, a.AsSpan().ToArray(), b.AsSpan().ToArray(), trees, linear, ranker.Weights(latin));
            var allowed = Eligibility.Allowed(text, latin, original, options);
            if (!latin && allowed.Count == 0) return original;
            return ranker.Predict(latin, original, options, allowed);
        }
        finally
        {
            a.Dispose();
            b.Dispose();
        }
    }

    /// <summary>Use full-match offsets only. Rent additional space for long text, without retaining input.</summary>
    private IReadOnlyList<EntitySpan> FindCandidates(string text, ReadOnlySpan<EntitySpan> a,
        ReadOnlySpan<EntitySpan> b)
    {
        if (a.IsEmpty && b.IsEmpty && (!gaps || !PossibleTitlePair(text)))
            return Array.Empty<EntitySpan>();
        Span<Word> words = stackalloc Word[64];
        Word[]? rental = null;
        int count = 0;
        try
        {
            foreach (var match in Words.EnumerateMatches(text))
            {
                if (count == words.Length)
                {
                    var next = ArrayPool<Word>.Shared.Rent(checked(count * 2));
                    words.CopyTo(next);
                    if (rental != null) ArrayPool<Word>.Shared.Return(rental, true);
                    words = rental = next;
                }
                words[count++] = new Word(match.Index, match.Index + match.Length);
            }
            return Select(text, words[..count], a, b);
        }
        finally
        {
            if (rental != null) ArrayPool<Word>.Shared.Return(rental, true);
        }
    }

    /// <summary>A gap proposal needs a literal space followed by an uppercase and lowercase letter.</summary>
    private static bool PossibleTitlePair(ReadOnlySpan<char> text)
    {
        // A rejection is definitive. Positive matches still go through the original regex.
        while (text.Length >= 5)
        {
            int offset = text[2..].IndexOf(' ');
            if (offset < 0) return false;
            int at = offset + 2;
            if (at + 2 >= text.Length) return false;
            if (char.IsUpper(text[at + 1]) && char.IsLower(text[at + 2])) return true;
            text = text[(at - 1)..];
        }
        return false;
    }

    // Proposal holds managed metadata. InlineArray keeps the buffer GC-visible without heap allocation.
    [InlineArray(8)]
    private struct LocalProposals
    {
        private Proposal first;
    }

    /// <summary>Combine equal boundaries, retaining the first detector's original metadata.</summary>
    private static int Merge(Span<Proposal> items, int count, ReadOnlySpan<EntitySpan> spans, int vote)
    {
        for (int i = 0; i < spans.Length; i++)
        {
            var span = spans[i];
            int j = 0;
            while (j < count && (items[j].Span.Start != span.Start || items[j].Span.Length != span.Length)) j++;
            if (j == count) items[count++] = new(span, vote);
            else items[j] = items[j] with { Vote = items[j].Vote | vote };
        }
        return count;
    }

    /// <summary>Recognize a possible title word by its first two letters.</summary>
    private static bool Title(Word word, string text) => word.End - word.Start >= 2 &&
        char.IsUpper(text[word.Start]) && char.IsLower(text[word.Start + 1]);

    /// <summary>Preserve maximal runs of two or three title words separated by one literal space.</summary>
    private static int Propose(Span<Proposal> items, int known, ReadOnlySpan<Word> words, string text)
    {
        int count = known;
        for (int i = 0; i + 1 < words.Length;)
        {
            int start = i++;
            if (!Title(words[start], text)) continue;
            while (i < words.Length && words[i].Start == words[i - 1].End + 1 &&
                text[words[i].Start - 1] == ' ' && Title(words[i], text)) i++;
            if (i - start is not (2 or 3)) continue;
            int a = words[start].Start, b = words[i - 1].End;
            int j = 0;
            while (j < known)
            {
                var s = items[j].Span;
                if (s.Start < b && s.Start + s.Length > a) break;
                j++;
            }
            if (j == known) items[count++] = new(new EntitySpan(a, b - a, "PERSON"), 0);
        }
        return count;
    }

    /// <summary>Keep short candidate buffers inline and always clear pooled references after use.</summary>
    private IReadOnlyList<EntitySpan> Select(string text, ReadOnlySpan<Word> words,
        ReadOnlySpan<EntitySpan> a, ReadOnlySpan<EntitySpan> b)
    {
        // Each gap consumes at least two words. The bound also includes both unmerged experts.
        int capacity = checked(a.Length + b.Length + (gaps ? words.Length / 2 : 0));
        LocalProposals local = default;
        Proposal[]? rental = null;
        Span<Proposal> items = local;
        if (capacity > items.Length) items = rental = ArrayPool<Proposal>.Shared.Rent(capacity);
        try
        {
            int count = Merge(items, 0, a, 1);
            count = Merge(items, count, b, 2);
            if (gaps) count = Propose(items, count, words, text);
            if (count == 0) return Array.Empty<EntitySpan>();
            return Rank(text, words, items[..count]);
        }
        finally
        {
            if (rental != null) ArrayPool<Proposal>.Shared.Return(rental, clearArray: true);
        }
    }

    /// <summary>Compute each score against the original union before any winner selection.</summary>
    private IReadOnlyList<EntitySpan> Rank(string text, ReadOnlySpan<Word> words, Span<Proposal> items)
    {
        bool needsRoute = false;
        foreach (var p in items) if (p.Vote is 1 or 2) { needsRoute = true; break; }
        int treeVote = 1, linearVote = 1;
        if (needsRoute)
        {
            Span<double> features = stackalloc double[RoutingFeatures.Count];
            RoutingFeatures.Extract(text, features);
            treeVote = trees.UseFeatures(features) ? 1 : 2;
            linearVote = linear.UseFeatures(features) ? 1 : 2;
        }
        uint context = FastFeatures.Context(text);
        for (int i = 0; i < items.Length; i++)
        {
            var p = items[i];
            double score = FastFeatures.Score(text, words, p, (p.Vote & treeVote) != 0,
                (p.Vote & linearVote) != 0, items, context, weights);
            items[i] = p with { Score = score };
        }
        return Resolve(items);
    }

    /// <summary>Ties follow the original stable order, then winners are returned in source order.</summary>
    private static IReadOnlyList<EntitySpan> Resolve(Span<Proposal> items)
    {
        if (items.Length == 1)
            return items[0].Score < 0 ? Array.Empty<EntitySpan>() : new EntitySpan[] { WithEvidence(items[0]) };
        items.Sort(static (x, y) =>
        {
            int byScore = y.Score.CompareTo(x.Score);
            if (byScore != 0) return byScore;
            int byStart = x.Span.Start.CompareTo(y.Span.Start);
            return byStart != 0 ? byStart : y.Span.Length.CompareTo(x.Span.Length);
        });
        // Compact winners into the consumed prefix. Only the exact output array escapes the call.
        int count = 0;
        for (int i = 0; i < items.Length; i++)
        {
            var entry = items[i];
            if (entry.Score < 0) break;
            var span = entry.Span;
            bool overlaps = false;
            for (int j = 0; j < count; j++)
            {
                var other = items[j].Span;
                if (other.Start < span.Start + span.Length && other.Start + other.Length > span.Start)
                {
                    overlaps = true;
                    break;
                }
            }
            if (!overlaps) items[count++] = entry;
        }
        if (count == 0) return Array.Empty<EntitySpan>();
        var result = new EntitySpan[count];
        for (int i = 0; i < count; i++) result[i] = WithEvidence(items[i]);
        if (count > 1) result.AsSpan().Sort(static (x, y) => x.Start.CompareTo(y.Start));
        return result;
    }

    /// <summary>Carry the existing zero-relative ranker score and Logs/News vote mask to the controller.</summary>
    private static EntitySpan WithEvidence(Proposal item) =>
        item.Span with { DetectorMargin = item.Score, DetectorVotes = item.Vote };
}

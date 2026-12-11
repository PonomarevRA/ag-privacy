using AgPrivacy;
using System.Text.RegularExpressions;
using System.Buffers.Binary;

/// <summary>Local span correction on top of the two immutable routing checkpoints.</summary>
internal sealed class SpanModel(IPersonDetector logs, IPersonDetector news, PersonTreeRouter trees,
    PersonBranchRouter linear, float[]? weights, bool noGaps = false) : IPersonDetector
{
    public const int Size = 1 << 18;
    public string Version => "AG-SPAN1";
    private static readonly Regex Words = new(@"\p{L}+(?:[-’']\p{L}+)*", RegexOptions.Compiled);
    internal sealed record Option(EntitySpan Span, int Vote, bool Baseline, bool Refit, int[] Features);

    /// <summary>Read only finite fixed-width coefficients from the research package.</summary>
    public static float[] Load(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length != 8 + 4 * Size || !data.AsSpan().StartsWith("AG-SPAN1"u8))
            throw new InvalidDataException("Invalid span weights.");
        float[] result = new float[Size];
        for (int i = 0; i < Size; i++)
        {
            result[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(8 + i * 4));
            if (!float.IsFinite(result[i])) throw new InvalidDataException("Nonfinite weight.");
        }
        return result;
    }

    /// <summary>Propose short capitalized sequences only in gaps left by both experts.</summary>
    private static IEnumerable<EntitySpan> Propose(Match[] words, string text, List<EntitySpan> known)
    {
        int start = 0;
        while (start < words.Length)
        {
            int stop = start + 1;
            if (Title(words[start]))
            {
                while (stop < words.Length && Title(words[stop]) &&
                    words[stop].Index == words[stop-1].Index + words[stop-1].Length + 1 &&
                    text[words[stop].Index-1] == ' ') stop++;
                int a = words[start].Index, b = words[stop-1].Index + words[stop-1].Length;
                if (stop-start is 2 or 3 && !known.Any(s => s.Start < b && s.Start+s.Length > a))
                    yield return new EntitySpan(a,b-a,"PERSON");
            }
            start = stop;
        }
    }

    private static bool Title(Match m) => m.Length >= 2 && char.IsUpper(m.ValueSpan[0]) && char.IsLower(m.ValueSpan[1]);

    /// <summary>Capture each proposed boundary once, always keeping the original detector metadata.</summary>
    public List<Option> Candidates(string text, bool? english = null)
    {
        bool useLogs = trees.UseLogs(text), useLinear = linear.UseLogs(text);
        var a = logs.Find(text);
        var b = news.Find(text);
        var words = Words.Matches(text).Cast<Match>().ToArray();
        var union = a.Concat(b).DistinctBy(s => (s.Start,s.Length)).ToList();
        var spans = union.Concat(noGaps ? Array.Empty<EntitySpan>() : Propose(words,text,union)).OrderBy(s => s.Start).ThenByDescending(s => s.Length);
        var results = new List<Option>();
        foreach (EntitySpan span in spans)
        {
            bool left = a.Any(s => Same(s,span)), right = b.Any(s => Same(s,span));
            int vote = (left ? 1 : 0) + (right ? 2 : 0);
            bool prior = useLogs ? left : right;
            bool other = useLinear ? left : right;
            var features = ShapeFeatures.Build(text, words, span, vote, prior, other, union);
            results.Add(new Option(span,vote,prior,other,features));
        }
        if (english.HasValue) Extended.Append(text, words, union, results, english.Value);
        return results;
    }

    private static bool Same(EntitySpan a, EntitySpan b) => a.Start == b.Start && a.Length == b.Length;

    /// <summary>Resolve overlaps by residual score, keeping source order in the public result.</summary>
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        if (weights == null) throw new InvalidOperationException("Missing model.");
        var ranked = new List<(EntitySpan Span,double Score)>();
        foreach (var opt in Candidates(text))
        {
            double score = opt.Baseline ? 1.25 : -1.25;
            foreach (int id in opt.Features) score += weights[id];
            if (score >= 0) ranked.Add((opt.Span,score));
        }
        var chosen = new List<EntitySpan>();
        foreach (var (span,_) in ranked.OrderByDescending(r => r.Score))
            if (!chosen.Any(s => s.Start < span.Start + span.Length && s.Start + s.Length > span.Start))
                chosen.Add(span);
        chosen.Sort((a,b) => a.Start.CompareTo(b.Start));
        return chosen;
    }
}

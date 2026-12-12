using System.Text.RegularExpressions;

namespace AgPrivacy.Next;

/// <summary>Local span correction on top of the two immutable routing checkpoints.</summary>
internal static class SpanModel
{
    public const int Size = 1 << 18;
    private static readonly Regex Words = new(@"\p{L}+(?:[-’']\p{L}+)*", RegexOptions.Compiled);
    internal readonly record struct Option(EntitySpan Span, double Score);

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
                    words[stop].Index == words[stop - 1].Index + words[stop - 1].Length + 1 &&
                    text[words[stop].Index - 1] == ' ') stop++;
                int a = words[start].Index, b = words[stop - 1].Index + words[stop - 1].Length;
                if (stop - start is 2 or 3 && !known.Any(s => s.Start < b && s.Start + s.Length > a))
                    yield return new EntitySpan(a, b - a, "PERSON");
            }
            start = stop;
        }
    }

    /// <summary>Use the same two-letter test for extra residual candidates.</summary>
    private static bool Title(Match m) => m.Length >= 2 && char.IsUpper(m.ValueSpan[0]) && char.IsLower(m.ValueSpan[1]);

    /// <summary>Capture each proposed boundary once, always keeping the original detector metadata.</summary>
    public static List<Option> Candidates(string text, bool english, EntitySpan[] a, EntitySpan[] b, PersonTreeRouter trees, PersonBranchRouter linear, PackedWeights weights)
    {
        Span<double> routing = stackalloc double[RoutingFeatures.Count];
        RoutingFeatures.Extract(text, routing);
        bool useLogs = trees.UseFeatures(routing), useLinear = linear.UseFeatures(routing);
        var words = Words.Matches(text).Cast<Match>().ToArray();
        var union = a.Concat(b).DistinctBy(s => (s.Start, s.Length)).ToList();
        var shape = new ShapeFeatures(text, words, union, weights);
        // Extended.Append performs the final boundary ordering for both original and generated options.
        var spans = union.Concat(Propose(words, text, union));
        var results = new List<Option>();
        foreach (EntitySpan span in spans)
        {
            bool left = a.Any(s => Same(s, span)), right = b.Any(s => Same(s, span));
            int vote = (left ? 1 : 0) + (right ? 2 : 0);
            bool prior = useLogs ? left : right;
            bool other = useLinear ? left : right;
            results.Add(new Option(span, shape.Score(span, vote, prior, other)));
        }
        Extended.Append(text, words, shape, results, english);
        return results;
    }

    private static bool Same(EntitySpan a, EntitySpan b) => a.Start == b.Start && a.Length == b.Length;
}

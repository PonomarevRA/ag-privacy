using AgPrivacy;
using System.Text.Json;

/// <summary>Apply a language-specific residual head while preserving accepted anchors against partial replacements.</summary>
internal sealed class SplitRanker
{
    private readonly float[] russian;
    private readonly float[] english;
    private readonly double ruExtend, ruDrop, enAdd, enDrop, enExtend;
    private readonly record struct Ranked(int Start, int End, double Score);
    private readonly record struct Hit(int Start, int End, bool Anchor);

    /// <summary>Load both fixed-size AG-SPAN1 heads and reject incomplete or nonfinite thresholds.</summary>
    internal SplitRanker(string folder)
    {
        russian = SpanModel.Load(Path.Combine(folder, "Split-Ru.bin"));
        english = SpanModel.Load(Path.Combine(folder, "Split-En.bin"));
        using var policy = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "policy.json")));
        double Number(string key)
        {
            double value = policy.RootElement.GetProperty(key).GetDouble();
            if (!double.IsFinite(value)) throw new InvalidDataException("Nonfinite threshold.");
            return value;
        }
        ruExtend = Number("ruExtend");
        ruDrop = Number("ruDrop");
        enAdd = Number("enAdd");
        enDrop = Number("enDrop");
        enExtend = Number("enExtend");
    }

    /// <summary>Use Fast v3 tie breaks, irrespective of how a proposal was generated.</summary>
    private static int Compare(Ranked a, Ranked b)
    {
        int byScore = b.Score.CompareTo(a.Score);
        if (byScore != 0) return byScore;
        int byStart = a.Start.CompareTo(b.Start);
        return byStart != 0 ? byStart : b.End.CompareTo(a.End);
    }

    /// <summary>Discard low-scoring base hits, then permit isolated English additions and one-word extensions.</summary>
    internal int[][] Predict(bool en, IReadOnlyList<EntitySpan> baseline, List<SpanModel.Option> options,
        HashSet<(int Start, int End)> allowed)
    {
        var weights = en ? english : russian;
        double drop = en ? enDrop : ruDrop;
        double extend = en ? enExtend : ruExtend;
        var scores = new Dictionary<(int, int), double>(options.Count);
        var ranked = new List<Ranked>(options.Count);
        foreach (var o in options)
        {
            double z = o.Baseline ? 1.25 : -1.25;
            foreach (int feature in o.Features) z += weights[feature];
            int a = o.Span.Start, b = a + o.Span.Length;
            scores.Add((a, b), z);
            ranked.Add(new Ranked(a, b, z));
        }
        var keep = new List<Hit>();
        foreach (var s in baseline)
        {
            int end = s.Start + s.Length;
            if (scores[(s.Start, end)] >= drop) keep.Add(new Hit(s.Start, end, true));
        }
        ranked.Sort(Compare);
        foreach (var p in ranked)
        {
            int index = Overlap(keep, p);
            if (index == -1)
            {
                if (en && p.Score >= enAdd) keep.Add(new Hit(p.Start, p.End, false));
                continue;
            }
            if (index < 0 || p.Score < extend || !allowed.Contains((p.Start,p.End))) continue;
            var old = keep[index];
            if (!old.Anchor) continue;
            if ((p.Start == old.Start && p.End > old.End) || (p.Start < old.Start && p.End == old.End))
                keep[index] = new Hit(p.Start, p.End, false);
        }
        keep.Sort(static (a,b) => a.Start.CompareTo(b.Start));
        return keep.Select(s => new[] { s.Start, s.End }).ToArray();
    }

    /// <summary>Return the sole intersecting hit, -1 if disjoint or -2 for multiple intersections.</summary>
    private static int Overlap(List<Hit> hits, Ranked p)
    {
        int index = -1;
        for (int i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            if (p.Start >= hit.End || p.End <= hit.Start) continue;
            if (index >= 0) return -2;
            index = i;
        }
        return index;
    }
}

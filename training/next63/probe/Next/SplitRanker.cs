namespace AgPrivacy.Next;

/// <summary>Apply a language-specific residual head while preserving accepted anchors against partial replacements.</summary>
internal sealed class SplitRanker
{
    private readonly PackedWeights russian;
    private readonly PackedWeights english;
    private readonly double ruExtend, ruDrop, enAdd, enDrop, enExtend;
    private readonly record struct Ranked(int Start, int End, double Score);
    private readonly record struct Hit(int Start, int End, bool Anchor);

    /// <summary>Frozen Fast v3 thresholds are part of the AGNANO01 format.</summary>
    internal SplitRanker(PackedWeights ru, PackedWeights en)
    {
        russian = ru;
        english = en;
        ruExtend = 0;
        enExtend = 3.5;
        enAdd = 3.5;
        ruDrop = enDrop = -1000000;
    }

    /// <summary>Use Fast v3 tie breaks, irrespective of how a proposal was generated.</summary>
    private static int Compare(Ranked a, Ranked b)
    {
        int byScore = b.Score.CompareTo(a.Score);
        if (byScore != 0) return byScore;
        int byStart = a.Start.CompareTo(b.Start);
        return byStart != 0 ? byStart : b.End.CompareTo(a.End);
    }

    internal PackedWeights Weights(bool en) => en ? english : russian;

    /// <summary>Discard low-scoring base hits, then permit isolated English additions and one-word extensions.</summary>
    internal EntitySpan[] Predict(bool en, IReadOnlyList<EntitySpan> baseline, List<SpanModel.Option> options,
        HashSet<(int Start, int End)> allowed)
    {
        double drop = en ? enDrop : ruDrop;
        double extend = en ? enExtend : ruExtend;
        var scores = new Dictionary<(int, int), double>(options.Count);
        var ranked = new List<Ranked>(options.Count);
        foreach (var o in options)
        {
            int a = o.Span.Start, b = a + o.Span.Length;
            scores.Add((a, b), o.Score);
            ranked.Add(new Ranked(a, b, o.Score));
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
            if (index < 0 || p.Score < extend || !allowed.Contains((p.Start, p.End))) continue;
            var old = keep[index];
            if (!old.Anchor) continue;
            if ((p.Start == old.Start && p.End > old.End) || (p.Start < old.Start && p.End == old.End))
                keep[index] = new Hit(p.Start, p.End, false);
        }
        keep.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var result = new EntitySpan[keep.Count];
        for (int i = 0; i < keep.Count; i++)
            result[i] = new EntitySpan(keep[i].Start, keep[i].End - keep[i].Start, "PERSON");
        return result;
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

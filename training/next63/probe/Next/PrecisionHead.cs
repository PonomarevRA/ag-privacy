namespace AgPrivacy.Next;

/// <summary>Learned boundary evidence for Russian multiword PERSON spans only.</summary>
internal sealed class PrecisionHead : IPersonDetector
{
    private readonly IPersonDetector inner;
    private readonly byte mode;
    private readonly float cut;
    private readonly float scale;
    private readonly byte[] weights;
    public string Version => NextPersonDetector.WeightedVersion;

    /// <summary>Load the signed 8-bit residual weights next to the immutable base package.</summary>
    internal PrecisionHead(IPersonDetector inner, Stream input)
    {
        this.inner = inner;
        using var reader = new BinaryReader(input);
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual("AGPREC02"u8)) throw new InvalidDataException();
        cut = reader.ReadSingle();
        scale = reader.ReadSingle();
        if (!float.IsFinite(cut) || !float.IsFinite(scale) || scale <= 0) throw new InvalidDataException();
        mode = reader.ReadByte();
        if (mode > 2) throw new InvalidDataException();
        weights = reader.ReadBytes(65536);
        if (weights.Length != 65536 || reader.BaseStream.ReadByte() != -1) throw new InvalidDataException();
    }

    /// <summary>Use the exact training hash for lowercase Cyrillic substrings, merging ё with е.</summary>
    private int Weight(uint tag, ReadOnlySpan<char> word)
    {
        uint h = tag;
        foreach (char c in word)
        {
            char x = char.ToLowerInvariant(c);
            h = unchecked((h ^ (x == 'ё' ? 'е' : x)) * 16777619u);
        }
        return (sbyte)weights[h & 65535];
    }

    /// <summary>Project exact form, affixes and internal trigrams into a shared 64 KiB vector.</summary>
    private bool Functional(ReadOnlySpan<char> word)
    {
        if (word.Length < 2 || word.Length > 40 || !char.IsUpper(word[0])) return false;
        foreach (char c in word)
            if (c is not (>= 'А' and <= 'я' or 'Ё' or 'ё')) return false;
        int score = (sbyte)weights[0] + 2 * Weight(1, word);
        for (int n = 2; n <= 5 && n < word.Length; n++)
            score += Weight(2, word[..n]) + Weight(3, word[^n..]);
        for (int i = 0; i + 3 <= word.Length; i++)
            score += Weight(4, word.Slice(i, 3));
        return score * scale >= cut;
    }

    /// <summary>Trim function words on the edges only. An isolated surname belongs to another task.</summary>
    private EntitySpan? Adjust(string text, EntitySpan hit)
    {
        int start = hit.Start, end = start + hit.Length;
        var source = text.AsSpan(start, hit.Length);
        int first = source.IndexOf(' ');
        if (first < 0 || (mode == 0 && first != source.LastIndexOf(' '))) return hit;
        while (true)
        {
            var part = text.AsSpan(start, end - start);
            int left = part.IndexOf(' ');
            if (left < 0) return null;
            int right = part.LastIndexOf(' ');
            if (Functional(part[..left])) start += left + 1;
            else if (mode != 2 && Functional(part[(right + 1)..])) end = start + right;
            else return start == hit.Start && end == hit.Start + hit.Length
                ? hit : new EntitySpan(start, end - start, "PERSON");
        }
    }

    /// <summary>Only copy the result list if at least one source interval changed.</summary>
    public IReadOnlyList<EntitySpan> Find(string text)
    {
        var before = inner.Find(text);
        List<EntitySpan>? after = null;
        for (int i = 0; i < before.Count; i++)
        {
            var hit = Adjust(text, before[i]);
            if (after == null)
            {
                if (hit is { } same && same.Start == before[i].Start && same.Length == before[i].Length) continue;
                after = new List<EntitySpan>(before.Count);
                for (int j = 0; j < i; j++) after.Add(before[j]);
            }
            if (hit is { } valid) after.Add(valid);
        }
        return after ?? before;
    }
}

using System.Buffers;

namespace AgPrivacy.Next;

/// <summary>Word offsets into the original string. No match objects or token strings survive the call.</summary>
internal readonly record struct Word(int Start, int End);

/// <summary>Reproduce AG-SPAN1 feature identities and ascending summation, without intermediate strings.</summary>
internal ref struct FastFeatures
{
    private const uint Seed = 2166136261u;
    private const string Vowels = "аеёиоуыэюяaeiouy";
    private Span<int> ids;
    private int used;
    private int[]? rental;
    private readonly PackedWeights weights;

    /// <summary>Borrow the initial sparse buffer and read the trained head without copying it.</summary>
    private FastFeatures(Span<int> buffer, PackedWeights weights)
    {
        ids = buffer;
        this.weights = weights;
    }

    /// <summary>Hash the same UTF-16 units as concatenation in the training extractor.</summary>
    private static uint Append(uint hash, ReadOnlySpan<char> part)
    {
        foreach (char c in part) hash = unchecked((hash ^ c) * 16777619u);
        return hash;
    }

    private static uint Prefix(string part) => Append(Seed, part);

    /// <summary>Use the same signed decimal representation as the original integer concatenation.</summary>
    private static uint Number(uint hash, int value)
    {
        if ((uint)value < 10) return unchecked((hash ^ (uint)('0' + value)) * 16777619u);
        Span<char> digits = stackalloc char[32];
        if (!value.TryFormat(digits, out int length)) throw new InvalidOperationException();
        return Append(hash, digits[..length]);
    }

    /// <summary>Zero coefficients have no effect. Grow only for unusually dense candidates.</summary>
    private void Add(uint hash)
    {
        int id = (int)(hash & (SpanModel.Size - 1));
        if (weights[id] == 0) return;
        if (used == ids.Length)
        {
            int[] next = ArrayPool<int>.Shared.Rent(checked(used * 2));
            ids.CopyTo(next);
            if (rental != null) ArrayPool<int>.Shared.Return(rental, true);
            rental = next;
            ids = next;
        }
        ids[used++] = id;
    }

    /// <summary>Lowercase a single regex word exactly as string.ToLowerInvariant does.</summary>
    private void Token(ReadOnlySpan<char> raw, string role, bool inside)
    {
        Span<char> scratch = stackalloc char[256];
        if (raw.Length > scratch.Length)
        {
            // Match the legacy fallback for unbounded letter runs in decoded log fragments.
            EmitToken(raw, raw.ToString().ToLowerInvariant(), role, inside);
            return;
        }
        int written = raw.ToLowerInvariant(scratch);
        if (written < 0) throw new InvalidOperationException("Token normalization failed.");
        EmitToken(raw, scratch[..written], role, inside);
    }

    /// <summary>Stream affixes, shape and character groups into FNV without slicing strings.</summary>
    private void EmitToken(scoped ReadOnlySpan<char> raw, scoped ReadOnlySpan<char> word, string role, bool inside)
    {
        bool caps = true;
        foreach (char c in raw) if (!char.IsUpper(c)) { caps = false; break; }
        string shape = raw.Length == 1 ? "initial" : caps ? "caps" : char.IsUpper(raw[0]) ? "title" : "lower";
        string script = word[0] is >= 'а' and <= 'я' or 'ё' ? "ru" : "en";
        uint h = Prefix(role);
        Add(Append(Append(h, shape), script));
        Add(Number(Append(h, "len"), Math.Min(raw.Length, 12)));
        if (!inside) Add(Append(Append(h, "context"), word));
        uint suffix = Append(h, "$"), prefix = Append(h, "^");
        for (int n = 1; n <= Math.Min(4, word.Length); n++)
        {
            Add(Append(suffix, word[^n..]));
            Add(Append(prefix, word[..n]));
            if (!inside) continue;
            Add(Append(Prefix("$"), word[^n..]));
            Add(Append(Prefix("^"), word[..n]));
        }
        if (!inside) return;
        uint cons = Prefix("cons"), vowels = Append(h, "v");
        foreach (char c in word)
        {
            if (Vowels.Contains(c)) vowels = unchecked((vowels ^ c) * 16777619u);
            else cons = unchecked((cons ^ c) * 16777619u);
        }
        Add(cons);
        Add(vowels);
        int edge = Math.Min(3, word.Length);
        Add(Append(Append(Append(Prefix("edges"), word[..edge]), "-"), word[^edge..]));
        uint tri = Prefix("tri");
        for (int i = 0; i + 3 <= word.Length; i++) Add(Append(tri, word.Slice(i, 3)));
    }

    /// <summary>Hash punctuation context once per message regardless of candidate count.</summary>
    public static uint Context(string text)
    {
        bool digit = false;
        foreach (char ch in text) if (char.IsDigit(ch)) { digit = true; break; }
        uint h = Append(Prefix("context"), text.Contains('=') ? "True" : "False");
        h = Append(h, text.Contains(':') ? "True" : "False");
        h = Append(h, text.Contains('{') ? "True" : "False");
        return Append(h, digit ? "True" : "False");
    }

    /// <summary>Find first intersecting token by exclusive end, including offsets inside hyphenated words.</summary>
    private static int First(ReadOnlySpan<Word> words, int a)
    {
        int lo = 0, hi = words.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (words[mid].End <= a) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Encode the same overlapping expert spans and up to two neighbors on either side.</summary>
    private void Collect(string text, scoped ReadOnlySpan<Word> words, Proposal item, bool prior, bool other,
        scoped ReadOnlySpan<Proposal> union, uint context)
    {
        int a = item.Span.Start, b = a + item.Span.Length;
        int first = First(words, a), end = first;
        while (end < words.Length && words[end].Start < b) end++;
        int count = end - first;
        Add(Prefix("bias"));
        Add(Number(Prefix("vote"), item.Vote));
        Add(Append(Append(Prefix("prior"), prior ? "True" : "False"), other ? "True" : "False"));
        Add(Number(Prefix("n"), count));
        Add(Number(Append(Number(Prefix("n/v"), count), "/"), item.Vote));
        Add(Number(Prefix("alen"), Math.Min(32, b - a)));
        Add(unchecked((Prefix("before") ^ (a == 0 ? '~' : text[a - 1])) * 16777619u));
        Add(unchecked((Prefix("after") ^ (b == text.Length ? '~' : text[b])) * 16777619u));
        Add(Number(Prefix("words"), Math.Min(words.Length / 4, 8)));
        Add(context);
        foreach (var option in union)
        {
            EntitySpan s = option.Span;
            if (option.Vote == 0 || s.Start >= b || s.Start + s.Length <= a || (s.Start == a && s.Length == b - a)) continue;
            uint start = Number(Prefix("overlap"), Math.Sign(a - s.Start));
            Add(Number(Append(start, "/"), Math.Sign(b - s.Start - s.Length)));
        }
        for (int i = Math.Max(first - 2, 0); i < Math.Min(end + 2, words.Length); i++)
        {
            string role = i < first ? (i == first - 1 ? "L1" : "L2") : i >= end ? (i == end ? "R0" : "R1") :
                i == first ? "F" : i == end - 1 ? "Z" : "M";
            Token(text.AsSpan(words[i].Start, words[i].End - words[i].Start), role, i >= first && i < end);
        }
    }

    /// <summary>Deduplicate hashes before summing, preserving the exact floating point order.</summary>
    public static double Score(string text, ReadOnlySpan<Word> words, Proposal item, bool prior, bool other,
        scoped ReadOnlySpan<Proposal> union, uint context, PackedWeights weights, double? bias = null)
    {
        Span<int> buffer = stackalloc int[256];
        var writer = new FastFeatures(buffer, weights);
        try
        {
            writer.Collect(text, words, item, prior, other, union, context);
            Span<int> sorted = writer.ids[..writer.used];
            sorted.Sort();
            double score = bias ?? (prior ? 1.25 : -1.25);
            int previous = -1;
            foreach (int id in sorted)
            {
                if (id != previous) score += weights[id];
                previous = id;
            }
            return score;
        }
        finally
        {
            if (writer.rental != null) ArrayPool<int>.Shared.Return(writer.rental, true);
        }
    }
}

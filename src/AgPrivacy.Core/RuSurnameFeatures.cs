namespace AgPrivacy;

/// <summary>One feature layout shared by the offline trainer and the PERSON expert.</summary>
internal static class RuSurnameFeatures
{
    internal const int ShapeBuckets = 16384;
    internal const int Size = 1 + ShapeBuckets + 65536;
    internal readonly record struct Token(int Start, string Word, int Style, bool Candidate)
    {
        internal int End => Start + Word.Length;
    }

    /// <summary>Keep UTF-16 offsets. Never extract the Cyrillic part of an identifier as a separate name.</summary>
    internal static List<Token> Scan(string text)
    {
        var result = new List<Token>();
        int i = 0;
        while (i < text.Length)
        {
            if (!IsWord(text[i])) { i++; continue; }
            int start = i;
            bool russian = true;
            bool upper = true;
            while (i < text.Length && IsWord(text[i]))
            {
                char c = text[i++];
                russian &= c is >= 'А' and <= 'я' or 'ё' or 'Ё';
                upper &= char.IsUpper(c);
            }
            int size = i - start;
            int style = upper ? 2 : char.IsUpper(text[start]) ? 1 : 0;
            string word = text[start..i].ToLowerInvariant().Replace('ё', 'е');
            result.Add(new(start, word, style, russian && size is >= 3 and <= 40));
        }
        return result;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Normalize productive case variants, preserving the derivational ending of the surname.</summary>
    internal static string Stem(string word)
    {
        foreach (var tail in Adjective)
        {
            if (word.Length <= tail.Length + 3 || !word.EndsWith(tail, StringComparison.Ordinal)) continue;
            var root = word[..^tail.Length];
            if (root.EndsWith("ск", StringComparison.Ordinal) || root.EndsWith("цк", StringComparison.Ordinal))
                return root;
        }
        foreach (string tail in Noun)
        {
            if (word.Length <= tail.Length + 3 || !word.EndsWith(tail, StringComparison.Ordinal)) continue;
            var root = word[..^tail.Length];
            if (Regular(root)) return root;
        }
        return word;
    }

    private static readonly string[] Adjective = ["ого","ому","ая","ой","ий","ую","ом","им"];
    private static readonly string[] Noun = ["ой","ым","а","у","е"];
    private static bool Regular(string stem) => stem.AsSpan()[^2..] is "ов" or "ев" or "ин" or "ын";

    /// <summary>Reproduce the existing AGS1 2–4-gram indices, then add a separate feature namespace.</summary>
    internal static void Encode(List<Token> tokens, int index, List<int> features)
    {
        features.Clear();
        features.Add(0);
        var token = tokens[index];
        string word = token.Word;
        string padded = "^" + word + "$";
        for (int i = 0; i < padded.Length - 1; i++)
        {
            uint hash = Mix(2166136261, padded[i]);
            for (int j = i + 1; j < Math.Min(i + 4, padded.Length); j++)
            {
                hash = Mix(hash, padded[j]);
                features.Add(1 + (int)(hash & (ShapeBuckets - 1)));
            }
        }
        string stem = Stem(word);
        Add(features, 1, word.AsSpan()[..Math.Min(3, word.Length)]);
        Add(features, 2, stem.AsSpan()[^Math.Min(3, stem.Length)..]);
        Add(features, 3, stem.AsSpan()[^2..]);
        Add(features, 4, word.AsSpan()[^Math.Min(4, word.Length)..]);
        Add(features, 5 + token.Style, "");
        Add(features, 10 + Math.Min(word.Length, 15), "");
        Add(features, 26 + token.Style, stem.AsSpan()[^2..]);
        Add(features, 30, word.AsSpan()[stem.Length..]);
        Add(features, 31, word.AsSpan((word.Length - 3) / 2, 3));
        if (Regular(stem)) Add(features, 32, word.AsSpan()[stem.Length..]);
        Shape(features, word);
        for (int delta = -3; delta <= 3; delta++)
        {
            if (delta == 0) continue;
            int at = index + delta;
            if (at < 0 || at >= tokens.Count)
            {
                Add(features, 50 + delta, "");
                continue;
            }
            var other = tokens[at];
            Add(features, 60 + delta, other.Word);
            Add(features, 70 + delta, other.Word.AsSpan(^Math.Min(3, other.Word.Length)..));
            Add(features, 80 + delta + 10 * other.Style, "");
        }
    }

    /// <summary>Represent vowel placement and the consonant sequence without the intervening vowels.</summary>
    private static void Shape(List<int> features, string word)
    {
        Span<char> shape = stackalloc char[40];
        Span<char> consonants = stackalloc char[40];
        int n = 0;
        for (int i = 0; i < word.Length; i++)
        {
            bool vowel = "аеёиоуыэюя".Contains(word[i]);
            shape[i] = vowel ? 'V' : 'C';
            if (!vowel) consonants[n++] = word[i];
        }
        Add(features, 33, shape[..word.Length]);
        Add(features, 34, consonants[..n]);
        Add(features, 35, shape[..Math.Min(5, word.Length)]);
    }

    private static uint Mix(uint hash, char c) => unchecked((hash ^ c) * 16777619u);

    /// <summary>Hash field and value together to distinguish left context, right context and morphology.</summary>
    private static void Add(List<int> features, int field, ReadOnlySpan<char> value)
    {
        uint hash = Mix(2166136261, (char)field);
        foreach (char c in value) hash = Mix(hash, c);
        features.Add(1 + ShapeBuckets + (int)(hash & 65535));
    }
}

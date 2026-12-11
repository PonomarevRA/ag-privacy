using AgPrivacy;
using System.Text.RegularExpressions;

/// <summary>Expand fixed candidates without modifying original votes, features or UTF-16 boundaries.</summary>
internal static class Extended
{
    private static readonly Regex EnglishContext = new(
        @"\b(?:the|a|an|in|was|with|for|by|of|to|at|from|on|is|as|and|or|has|had|that|were|his|her|he|she|its|it|during|before|after|this|been|are|which|who)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Route Latin-only proposals to the English head only with two English context cues.</summary>
    internal static bool EnglishCue(string text) => EnglishContext.Count(text) >= 2;

    /// <summary>Allow Latin-specific candidates without a language cue, but never with Cyrillic letters.</summary>
    internal static bool IsLatinOnly(string text)
    {
        bool latin = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!System.Text.Rune.IsLetter(rune)) continue;
            int c = rune.Value;
            if (c is >= 0x400 and <= 0x52f or >= 0x1c80 and <= 0x1c8f or
                >= 0x2de0 and <= 0x2dff or >= 0xa640 and <= 0xa69f or >= 0x1e030 and <= 0x1e08f)
                return false;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 0xc0 and <= 0x24f or
                >= 0x1e00 and <= 0x1eff or >= 0xa720 and <= 0xa7ff or >= 0xab30 and <= 0xab6f)
                latin = true;
        }
        return latin;
    }

    /// <summary>Keep literal spaces as boundaries, allowing a dotted English initial before the space.</summary>
    internal static bool Joined(string text, Match left, Match right, bool en)
    {
        int start = left.Index + left.Length;
        var gap = text.AsSpan(start, right.Index - start);
        return gap.SequenceEqual(" ") || en && left.Length == 1 && gap.SequenceEqual(". ");
    }

    /// <summary>Initials participate only in the English route.</summary>
    private static bool Capitalized(Match word, bool en) => char.IsUpper(word.ValueSpan[0]) &&
        (word.Length == 1 ? en : char.IsLower(word.ValueSpan[1]));

    /// <summary>Add adjacent triples for original pairs. Also slide inside English title runs.</summary>
    internal static void Append(string text, Match[] words, List<EntitySpan> union,
        List<SpanModel.Option> options, bool en)
    {
        var original = new HashSet<(int, int)>();
        foreach (var o in options)
            original.Add((o.Span.Start, o.Span.Start + o.Span.Length));
        var seen = new HashSet<(int, int)>(original);
        for (int i = 0; i + 1 < words.Length; i++)
        {
            if (!Capitalized(words[i], en)) continue;
            int start = words[i].Index;
            for (int j = i + 1; j <= i + 2 && j < words.Length; j++)
            {
                if (!Capitalized(words[j], en) || !Joined(text, words[j-1], words[j], en)) break;
                int end = words[j].Index + words[j].Length;
                if (!en && (j == i + 1 || !(original.Contains((start, words[j-1].Index + words[j-1].Length)) ||
                    original.Contains((words[i+1].Index, end))))) continue;
                if (!seen.Add((start, end))) continue;
                var span = new EntitySpan(start, end-start, "PERSON");
                var ids = ShapeFeatures.Build(text, words, span, 0, false, false, union);
                options.Add(new SpanModel.Option(span, 0, false, false, ids));
            }
        }
        options.Sort(static (a,b) => a.Span.Start == b.Span.Start ?
            b.Span.Length.CompareTo(a.Span.Length) : a.Span.Start.CompareTo(b.Span.Start));
    }
}

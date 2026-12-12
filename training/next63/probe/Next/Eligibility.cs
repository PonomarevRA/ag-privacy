using System.Text.RegularExpressions;

namespace AgPrivacy.Next;

/// <summary>Allow a single adjacent word around an unchanged two-word anchor.</summary>
internal static class Eligibility
{
    private static readonly Regex Words = new(@"\p{L}+(?:[-’']\p{L}+)*", RegexOptions.Compiled);
    private static readonly Regex Russian = new(@"\A[А-ЯЁ][а-яё]+(?:[-’'][А-ЯЁ][а-яё]+)*\z", RegexOptions.Compiled);
    private static readonly Regex Patronymic = new(@"(?:вич|вна|ична|ович|евич|оглы|кызы)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // A patronymic already inside a correct two-word name cannot by itself justify a leading word.
    private static readonly Regex FamilyEnding = new(
        @"(?:ова?|ева?|ёва?|ина?|ына?|ский|ская|цкий|цкая|енко|ян|янц|швили|дзе|ук|юк|чук|вич|оглы|кызы)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Compute eligible absolute UTF-16 ranges against the original, unfiltered predictions.</summary>
    internal static HashSet<(int Start, int End)> Allowed(string text, bool en,
        IReadOnlyList<EntitySpan> baseline, List<SpanModel.Option> options)
    {
        var result = new HashSet<(int, int)>();
        if (baseline.Count == 0) return result;
        var anchors = new HashSet<(int, int)>();
        foreach (var hit in baseline) anchors.Add((hit.Start, hit.Start + hit.Length));
        foreach (var option in options)
        {
            int start = option.Span.Start;
            int end = start + option.Span.Length;
            string part = text.Substring(start, end - start);
            var words = Words.Matches(part);
            if (words.Count != 3 || words[0].Index != 0 || words[2].Index + words[2].Length != part.Length) continue;
            if (!anchors.Contains((start + words[1].Index, end)) &&
                !anchors.Contains((start, start + words[1].Index + words[1].Length))) continue;
            if (!Extended.Joined(part, words[0], words[1], en) || !Extended.Joined(part, words[1], words[2], en))
                continue;
            if (!en && !RussianTriple(words)) continue;
            if (!en && anchors.Contains((start + words[1].Index, end)) &&
                !FamilyEnding.IsMatch(words[0].ValueSpan)) continue;
            result.Add((start, end));
        }
        return result;
    }

    /// <summary>Require three Cyrillic title words and an explicit patronymic-like ending.</summary>
    private static bool RussianTriple(MatchCollection words)
    {
        bool patronymic = false;
        foreach (Match word in words)
        {
            if (!Russian.IsMatch(word.ValueSpan)) return false;
            patronymic |= Patronymic.IsMatch(word.ValueSpan);
        }
        return patronymic;
    }
}

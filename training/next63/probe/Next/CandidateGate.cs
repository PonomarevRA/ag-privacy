using System.Text.RegularExpressions;

namespace AgPrivacy.Next;

/// <summary>Cheap necessary conditions only. Exact eligibility is still checked by the rankers.</summary>
internal static class CandidateGate
{
    // Match a superset of hyphenated Cyrillic triples and all accepted declensions.
    private static readonly Regex Triple = new(@"[А-ЯЁ][а-яё][-а-яА-ЯёЁ'’]* +[А-ЯЁ][а-яё][-а-яА-ЯёЁ'’]* +[А-ЯЁ][а-яё]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Ending = new(@"вич|вна|ична|оглы|кызы|вно|вне|вну|вны",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A Russian extension requires three adjacent title words and a patronymic witness.</summary>
    internal static bool Possible(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (c is not (>= 'А' and <= 'Я' or 'Ё')) continue;
            if (++count == 3) return Triple.IsMatch(text) && Ending.IsMatch(text);
        }
        return false;
    }

    /// <summary>English gap proposals require at least two uppercase tokens.</summary>
    internal static bool TwoCapitals(string text)
    {
        int count = 0;
        foreach (char c in text)
            if (char.IsUpper(c) && ++count == 2) return true;
        return false;
    }
}

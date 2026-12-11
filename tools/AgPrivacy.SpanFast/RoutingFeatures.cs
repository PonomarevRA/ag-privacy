using System;
using System.Collections.Generic;

namespace AgPrivacy;

/// <summary>Shared AGROUTE1 feature order for offline training and allocation-free inference.</summary>
public static class RoutingFeatures
{
    // A change in semantics or order requires a new weight format.
    private enum F
    {
        LengthLog, WordsLog, MeanWordLength, UpperRate, DigitRate, SpaceRate, PunctuationRate,
        CyrillicRate, LatinRate, MixedScripts, MixedWords, ScriptSwitches, ShortWordsRate,
        LowerWordsRate, UpperWords, TitleRate, TitleWords, Initials, TitlePairs, TitleTriples,
        LongestTitleRun, OnlyTwoOrThreeTitles, LowerBeforeTitle, LowerAfterTitle, LabelBeforeTitle,
        PunctuationAfterTitle, Colon, Equals, Comma, Semicolon, Period, Quotes, Brackets,
        Braces, Slash, Backslash, Underscore, Hyphen, At, Ampersand, Pipe, LineBreaks, Tabs,
        NumberSign, NumberRuns, LongDigitRuns, TimeSeparator, DigitPrefix, UpperPrefix,
        BracketPrefix, SentenceEnding, StartsTitle, EndsTitle, CamelCase, LetterDigitEdges,
        JoinedKey, JsonKey, EscapedQuote, QuerySeparator, FieldSeparators, NumericDate,
        SpacedPunctuation, ColonWithSpace, LogLevel, TimestampPrefix, TitleWithDigits,
        TitleWithFieldSeparator, TechnicalPunctuation, SentenceWithLowerWords
    }

    public const int Count = (int)F.SentenceWithLowerWords + 1;
    public static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(Enum.GetNames<F>());

    /// <summary>Writes exactly Count measurements. An empty or whitespace-only row yields zeros.</summary>
    public static void Extract(string text, Span<double> output)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (output.Length < Count)
            throw new ArgumentException("Feature buffer is too short.", nameof(output));
        Span<double> values = output[..Count];
        values.Clear();
        ReadOnlySpan<char> row = text.AsSpan().Trim();
        if (row.IsEmpty)
            return;
        var state = new Counts();
        int i = 0;
        while (i < row.Length)
        {
            char c = row[i];
            if (char.IsLetter(c))
            {
                int start = i++;
                while (i < row.Length && char.IsLetter(row[i]))
                    i++;
                state.AddWord(row, start, i, values);
            }
            else if (char.IsDigit(c))
            {
                int start = i++;
                while (i < row.Length && char.IsDigit(row[i]))
                    i++;
                state.Digits += i - start;
                values[(int)F.NumberRuns]++;
                if (i - start >= 4)
                    values[(int)F.LongDigitRuns]++;
                if (start > 0 && char.IsLetter(row[start - 1]))
                    values[(int)F.LetterDigitEdges]++;
                if (i < row.Length && char.IsLetter(row[i]))
                    values[(int)F.LetterDigitEdges]++;
            }
            else
            {
                state.AddSeparator(row, i++, values);
            }
        }
        state.Finish(row, values);
    }

    /// <summary>Accumulates one row on the stack. Only the preceding token shape is retained.</summary>
    private struct Counts
    {
        public int Digits;
        private int letters, upper, cyrillic, latin, spaces, words, lowerWords, shortWords;
        private int titleRun, previousEnd, previousScript;
        private bool previousLower, previousTitle;

        /// <summary>Measures case, script and neighboring title-case words without retaining tokens.</summary>
        public void AddWord(ReadOnlySpan<char> row, int start, int end, Span<double> values)
        {
            ReadOnlySpan<char> word = row[start..end];
            int capitals = 0, script = 0;
            foreach (char c in word)
            {
                if (char.IsUpper(c))
                    capitals++;
                if (c is >= '\u0400' and <= '\u052F')
                {
                    cyrillic++;
                    script |= 1;
                }
                else if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '\u00C0' and <= '\u024F')
                {
                    latin++;
                    script |= 2;
                }
            }
            if (script == 3)
                values[(int)F.MixedWords]++;
            if ((previousScript & script) == 0 && previousScript != 0 && script != 0)
                values[(int)F.ScriptSwitches]++;
            previousScript = script;
            letters += word.Length;
            upper += capitals;
            words++;
            if (word.Length <= 3)
                shortWords++;
            bool lower = capitals == 0;
            bool title = capitals == 1 && char.IsUpper(word[0]);
            bool upperWord = capitals == word.Length && word.Length > 1;
            if (lower)
                lowerWords++;
            if (upperWord)
                values[(int)F.UpperWords]++;
            if (!lower && !title && !upperWord)
                values[(int)F.CamelCase]++;
            if (words == 1)
            {
                values[(int)F.StartsTitle] = title ? 1 : 0;
                values[(int)F.UpperPrefix] = upperWord ? 1 : 0;
            }
            if (words <= 3 && IsLevel(word))
                values[(int)F.LogLevel] = 1;

            ReadOnlySpan<char> gap = row[previousEnd..start].Trim();
            bool adjacent = gap.IsEmpty || gap is "." or "-";
            if (title)
            {
                values[(int)F.TitleWords]++;
                if (word.Length == 1 && end < row.Length && row[end] == '.')
                    values[(int)F.Initials]++;
                if (previousLower && adjacent)
                    values[(int)F.LowerBeforeTitle]++;
                if (gap.IndexOfAny(':', '=') >= 0)
                    values[(int)F.LabelBeforeTitle]++;
                if (end < row.Length && char.IsPunctuation(row[end]))
                    values[(int)F.PunctuationAfterTitle]++;
            }
            if (lower && previousTitle && adjacent)
                values[(int)F.LowerAfterTitle]++;
            if (!title || !adjacent)
                titleRun = 0;
            if (title)
                titleRun++;
            if (titleRun >= 2)
                values[(int)F.TitlePairs]++;
            if (titleRun >= 3)
                values[(int)F.TitleTriples]++;
            values[(int)F.LongestTitleRun] = Math.Max(values[(int)F.LongestTitleRun], titleRun);
            previousEnd = end;
            previousTitle = title;
            previousLower = lower;
        }

        /// <summary>Counts punctuation and compact field, time and query separators.</summary>
        public void AddSeparator(ReadOnlySpan<char> row, int index, Span<double> values)
        {
            char c = row[index];
            char before = index == 0 ? '\0' : row[index - 1];
            char after = index + 1 == row.Length ? '\0' : row[index + 1];
            if (char.IsWhiteSpace(c))
                spaces++;
            if (char.IsWhiteSpace(before) && c is '.' or ',' or ':' or ';' or '!' or '?')
                values[(int)F.SpacedPunctuation]++;
            if (char.IsDigit(before) && char.IsDigit(after))
            {
                if (c == ':')
                    values[(int)F.TimeSeparator]++;
                if (c is '.' or '-' or '/')
                    values[(int)F.NumericDate]++;
            }
            switch (c)
            {
                case ':':
                    values[(int)F.Colon]++;
                    if (before == '"') values[(int)F.JsonKey]++;
                    if (char.IsWhiteSpace(after)) values[(int)F.ColonWithSpace]++;
                    break;
                case '=': values[(int)F.Equals]++; break;
                case ',': values[(int)F.Comma]++; break;
                case ';': values[(int)F.Semicolon]++; break;
                case '.': values[(int)F.Period]++; break;
                case '"' or '\'' or '«' or '»' or '“' or '”': values[(int)F.Quotes]++; break;
                case '[' or ']' or '(' or ')': values[(int)F.Brackets]++; break;
                case '{' or '}': values[(int)F.Braces]++; break;
                case '/': values[(int)F.Slash]++; break;
                case '\\':
                    values[(int)F.Backslash]++;
                    if (after == '"') values[(int)F.EscapedQuote]++;
                    break;
                case '_': values[(int)F.Underscore]++; break;
                case '-': values[(int)F.Hyphen]++; break;
                case '@': values[(int)F.At]++; break;
                case '&': values[(int)F.Ampersand]++; break;
                case '|': values[(int)F.Pipe]++; break;
                case '\n' or '\r': values[(int)F.LineBreaks]++; break;
                case '\t': values[(int)F.Tabs]++; break;
                case '#' or '№': values[(int)F.NumberSign]++; break;
            }
            if (c is '=' or ':' && (char.IsLetterOrDigit(before) || before == '_'))
                values[(int)F.JoinedKey]++;
            if (c is '&' or '?' && char.IsLetter(after))
                values[(int)F.QuerySeparator]++;
        }

        /// <summary>Computes normalized rates and interactions from the completed row.</summary>
        public readonly void Finish(ReadOnlySpan<char> row, Span<double> values)
        {
            double size = row.Length, wordCount = Math.Max(words, 1), letterCount = Math.Max(letters, 1);
            double titles = values[(int)F.TitleWords];
            bool terminal = row[^1] is '.' or '!' or '?' or '…';
            bool startsDigit = char.IsDigit(row[0]);
            bool bracket = row[0] is '[' or '{' or '(';
            values[(int)F.LengthLog] = Math.Log(1 + size);
            values[(int)F.WordsLog] = Math.Log(1.0 + words);
            values[(int)F.MeanWordLength] = letters / wordCount;
            values[(int)F.UpperRate] = upper / letterCount;
            values[(int)F.DigitRate] = Digits / size;
            values[(int)F.SpaceRate] = spaces / size;
            values[(int)F.PunctuationRate] = (size - letters - Digits - spaces) / size;
            values[(int)F.CyrillicRate] = cyrillic / letterCount;
            values[(int)F.LatinRate] = latin / letterCount;
            values[(int)F.MixedScripts] = cyrillic > 0 && latin > 0 ? 1 : 0;
            values[(int)F.ShortWordsRate] = shortWords / wordCount;
            values[(int)F.LowerWordsRate] = lowerWords / wordCount;
            values[(int)F.TitleRate] = titles / wordCount;
            values[(int)F.OnlyTwoOrThreeTitles] = words is 2 or 3 && words == titles ? 1 : 0;
            values[(int)F.DigitPrefix] = startsDigit ? 1 : 0;
            values[(int)F.BracketPrefix] = bracket ? 1 : 0;
            values[(int)F.SentenceEnding] = terminal ? 1 : 0;
            values[(int)F.EndsTitle] = previousTitle && previousEnd == row.Length ? 1 : 0;
            values[(int)F.FieldSeparators] = values[(int)F.Colon] + values[(int)F.Equals] +
                values[(int)F.Semicolon] + values[(int)F.Tabs] + values[(int)F.Pipe];
            values[(int)F.TimestampPrefix] = (startsDigit || bracket) && values[(int)F.TimeSeparator] > 0 ? 1 : 0;
            values[(int)F.TitleWithDigits] = titles >= 2 && Digits > 0 ? 1 : 0;
            values[(int)F.TitleWithFieldSeparator] = titles >= 2 && values[(int)F.FieldSeparators] > 0 ? 1 : 0;
            values[(int)F.TechnicalPunctuation] = values[(int)F.Equals] + values[(int)F.Backslash] +
                values[(int)F.Braces] + values[(int)F.Underscore] + values[(int)F.Pipe] + values[(int)F.At];
            values[(int)F.SentenceWithLowerWords] = terminal && lowerWords >= 3 ? 1 : 0;
        }

        /// <summary>Recognizes conventional uppercase severity markers near the beginning.</summary>
        private static bool IsLevel(ReadOnlySpan<char> word) =>
            word is "INFO" or "WARN" or "WARNING" or "ERROR" or "FATAL" or "DEBUG" or "TRACE";
    }
}

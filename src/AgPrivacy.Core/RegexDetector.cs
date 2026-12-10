using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AgPrivacy;

/// <summary>Source-generated regex проверяют полную неделимую строку; таймаут никогда не разрешает raw fallback.</summary>
public static class RegexDetector
{
    internal const int MatchPriority = 100;

    /// <summary>Check for a compiled pattern of one type without collecting all matching spans.</summary>
    internal static bool HasMatch(string text, string type, bool wholeValue = false)
    {
        foreach (var rule in GeneratedRules.All)
        {
            if (rule.Type != type) continue;
            if (!wholeValue)
            {
                if (rule.Pattern.IsMatch(text)) return true;
                continue;
            }

            ArgumentNullException.ThrowIfNull(text, "input");
            var matches = rule.Pattern.EnumerateMatches(text.AsSpan());
            if (matches.MoveNext() && matches.Current.Length == text.Length) return true;
        }
        return false;
    }

    public static IReadOnlyList<EntitySpan> Find(string text) => Find(text, type: null);

    /// <summary>Collect only the requested entity type while retaining the usual scan limits.</summary>
    internal static List<EntitySpan> Find(string text, string? type)
    {
        ArgumentNullException.ThrowIfNull(text, "input");
        var spans = new List<EntitySpan>();
        long started = Stopwatch.GetTimestamp();
        foreach (var rule in GeneratedRules.All)
        {
            if (type is not null && rule.Type != type) continue;
            foreach (var match in rule.Pattern.EnumerateMatches(text.AsSpan()))
            {
                if (BudgetExceeded(started) || spans.Count >= PrivacyLimits.Entities) throw new InvalidOperationException("analysis-limit");
                if (match.Length > 0) spans.Add(new(match.Index, match.Length, rule.Type, MatchPriority));
            }
            if (BudgetExceeded(started)) throw new InvalidOperationException("analysis-limit");
        }
        return spans;
    }

    /// <summary>Preserve the previous whole-millisecond cutoff without allocating a stopwatch.</summary>
    private static bool BudgetExceeded(long started) =>
        Stopwatch.GetElapsedTime(started).Ticks >= 251 * TimeSpan.TicksPerMillisecond;
}

/// <summary>Тип и скомпилированный при сборке распознаватель; значения не исполняют конфигурацию.</summary>
public sealed record RegexRule(string Id, string Type, Regex Pattern);

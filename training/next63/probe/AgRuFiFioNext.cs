namespace AgPrivacy;

/// <summary>AG-RuFIFIO-Next. Share a detector across calls. Mixed routing adds per-leaf JSON verification.</summary>
public sealed class AgRuFiFioNext : IPersonDetector
{
    private readonly NextPersonDetector detector = new();
    private static readonly NextVerifier Verifier = new();

    /// <summary>Validate both embedded components before the host accepts any traffic.</summary>
    public AgRuFiFioNext() => _ = Verifier;

    public string Version { get; } = NextPersonDetector.WeightedVersion + "/" + NextVerifier.Digest + "/cal2";

    /// <summary>Detect PERSON candidates in plain text without assuming a JSON role.</summary>
    public IReadOnlyList<EntitySpan> Find(string text) => detector.Find(text);

    /// <summary>Only a learned whole-leaf PERSON candidate can be vetoed. Rules run independently.</summary>
    internal bool Keep(string value, List<EntitySpan> hits, LogLeafContext context)
    {
        if (Verifier.UseTrust && (hits.Count == 0 || (hits.Count == 1 && hits[0].Type == "PERSON"
            && hits[0].Start == 0 && hits[0].Length == value.Length)))
        {
            bool missing = hits.Count == 0;
            bool? accepted = Verifier.TrustPair(value, context, missing ? null : hits[0]);
            if (accepted.HasValue)
            {
                if (missing && accepted.Value) hits.Add(new EntitySpan(0, value.Length, "PERSON"));
                return accepted.Value;
            }
        }
        // Consider recovery only for a complete JSON leaf without a detector hit.
        if (hits.Count == 0 && Verifier.TryRecover(value))
            hits.Add(new EntitySpan(0, value.Length, "PERSON"));
        if (hits.Count != 1 || hits[0].Type != "PERSON")
            return true;
        var trimmed = value.AsSpan().Trim();
        if (hits[0].Length != trimmed.Length || hits[0].Start != value.Length - value.AsSpan().TrimStart().Length)
            return true;
        return Verifier.Keep(value, context.Owner.Parent, context.Siblings(), context.Owner.Prose);
    }
}

/// <summary>Bounded schema metadata shared only within the current object, including keys after a value.</summary>
internal sealed class LogObjectContext(string parent, string prose)
{
    internal string Parent { get; } = parent;
    internal string Prose { get; } = prose;
    internal List<string> Keys { get; } = [];

    /// <summary>Ignore excessive schema detail rather than building unbounded per-leaf strings.</summary>
    internal void Add(string name)
    {
        if (Keys.Count < 16 && name.Length <= 64)
            Keys.Add(name);
    }
}

/// <summary>Object identity and field distinguish identical strings at different JSON paths.</summary>
internal sealed record LogLeafContext(LogObjectContext Owner, string? Field)
{
    /// <summary>Use adjacent field names only. Their values never enter the context vector.</summary>
    internal string Siblings() => string.Join(' ', Owner.Keys.Where(key => key != Field));
}

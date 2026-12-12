namespace AgPrivacy;

/// <summary>Распознанный интервал в UTF-16; исходное значение в метаданные результата не включается.</summary>
public readonly record struct EntitySpan(int Start, int Length, string Type, int Priority = 0, bool UrlEncoded = false)
{
    internal int JsonEscapeLayers { get; init; }
    internal bool JsonNumber { get; init; }
    // Benchmark-local evidence travels with the exact winning span. No text or request state is cached.
    internal double? DetectorMargin { get; init; }
    internal int DetectorVotes { get; init; }
}

public interface IPersonDetector
{
    string Version { get; }
    IReadOnlyList<EntitySpan> Find(string text);
}
public static class PrivacyLimits
{
    public const int InputBytes = 262144;
    public const int Nodes = 10000;
    public const int Depth = 32;
    public const int Entities = 4096;
}

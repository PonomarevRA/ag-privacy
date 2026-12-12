using System.Security.Cryptography;

namespace AgPrivacy;

/// <summary>One immutable paired PERSON detector shared by all Next instances.</summary>
internal sealed class NextPersonDetector : IPersonDetector
{
    private const string Digest = "8df208bafeecc8c915daf5aae5be94c2324f0f5659cc3061fa45afecbf817ca4";
    internal const string WeightedVersion = "AG-RuFIFIO-Next/" + Digest;
    private static readonly IPersonDetector Shared = Load();

    /// <summary>Force resource validation at construction, before the first record is accepted.</summary>
    internal NextPersonDetector() => _ = Shared;

    public string Version => WeightedVersion;

    /// <summary>Preserve the UTF-16 offsets of the original text. No request state is cached.</summary>
    public IReadOnlyList<EntitySpan> Find(string text) => Shared.Find(text);

    /// <summary>Verify the exact ordered pair of embedded weights before parsing the first block.</summary>
    private static IPersonDetector Load()
    {
        using var data = Open("AgPrivacy.Next.base");
        using var head = Open("AgPrivacy.Next.head");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, data);
        Append(hash, head);
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != Digest)
            throw new InvalidDataException("Unexpected AG-RuFIFIO-Next weights.");

        return new Next.PrecisionHead(Next.NextModel.Load(data), head);
    }

    /// <summary>Never fall back silently if the package is missing a trained component.</summary>
    private static Stream Open(string name) =>
        typeof(NextPersonDetector).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException($"Missing model resource {name}.");

    /// <summary>Hash without materializing another copy of the package, then rewind for inference.</summary>
    private static void Append(IncrementalHash hash, Stream stream)
    {
        Span<byte> buffer = stackalloc byte[4096];
        int count;
        while ((count = stream.Read(buffer)) != 0)
            hash.AppendData(buffer[..count]);
        stream.Position = 0;
    }
}

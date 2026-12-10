using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AgPrivacy;

/// <summary>Детерминированные domain-separated aliases; ключ предоставляется доверенным host и удаляется при Dispose.</summary>
public sealed class Pseudonymizer : IDisposable
{
    private const int StackFrameLimit = 512;
    private const string MarkerPrefix = "[REDACTED:v1:";
    private readonly byte[] key;
    private readonly string scope;
    private bool disposed;
    private readonly object sync = new();

    /// <summary>Принимает случайный ключ не короче32байт; scope задаёт рабочее пространство/сервис/задачу.</summary>
    public Pseudonymizer(ReadOnlySpan<byte> key, string scope)
    {
        if (key.Length < 32 || key.Length > 128 || string.IsNullOrWhiteSpace(scope) || scope.Length > 128)
            throw new ArgumentException("invalid-key-or-scope");
        this.key = key.ToArray();
        this.scope = scope;
    }

    /// <summary>Создаёт явно маркированный HMAC-SHA256; не раскрывает длину, начало или конец оригинала.</summary>
    public string Replace(string type, string value)
    {
        lock (sync) return ReplaceCore(type, value);
    }

    /// <summary>Add a display rule code without changing how the original value is hashed.</summary>
    internal string ReplaceForDisplay(string type, string value, string rule)
    {
        string marker = Replace(type, value);
        return $"{MarkerPrefix}{rule}:{marker[MarkerPrefix.Length..]}";
    }

    /// <summary>Generate a shape-preserving display substitute with its own HMAC domain.</summary>
    internal string ReplaceWithShape(string type, string value)
    {
        Span<byte> seed = stackalloc byte[HMACSHA256.HashSizeInBytes];
        try
        {
            lock (sync) ComputeDigest("ag-privacy-display-shape-v1", type, value, seed);
            return DisplayValueSubstitution.Replace(value, seed, type == "GUID");
        }
        finally { CryptographicOperations.ZeroMemory(seed); }
    }

    /// <summary>Identify a stream replacement in a separate HMAC domain with exact input semantics.</summary>
    internal string StreamJournalId(string type, string value)
    {
        Span<byte> digest = stackalloc byte[HMACSHA256.HashSizeInBytes];
        try
        {
            lock (sync) ComputeDigest("ag-privacy-stream-journal-v1", type, value, digest);
            return Convert.ToHexStringLower(digest);
        }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }

    /// <summary>Весь MAC вычисляется под тем же lock, что и обнуление ключа.</summary>
    private string ReplaceCore(string type, string value)
    {
        string canonical = value;
        if (type == "GUID" && Guid.TryParse(value, out Guid guid)) canonical = guid.ToString("D");
        // Секреты сохраняют точные codepoints; PERSON не пытается отождествлять склонения или разных людей.
        if (type == "PERSON") canonical = value.Normalize(NormalizationForm.FormC).Trim().ToUpperInvariant();
        Span<byte> digest = stackalloc byte[HMACSHA256.HashSizeInBytes];
        try
        {
            ComputeDigest("ag-privacy-hmac-v1", type, canonical, digest);
            return $"{MarkerPrefix}{Convert.ToHexStringLower(digest)}]";
        }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }

    /// <summary>Derive a digest with the selected purpose and the host's scope while holding the key lock.</summary>
    private void ComputeDigest(string purpose, string type, string value, Span<byte> digest)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!PrivacyPolicy.EntityTypes.Contains(type)) throw new ArgumentException("invalid-entity-type");

        Encoding encoding = Encoding.UTF8;
        int purposeBytes = encoding.GetByteCount(purpose);
        int scopeBytes = encoding.GetByteCount(scope);
        int typeBytes = encoding.GetByteCount(type);
        int valueBytes = encoding.GetByteCount(value);
        int length = checked(4 * sizeof(int) + purposeBytes + scopeBytes + typeBytes + valueBytes);
        byte[]? rented = null;
        Span<byte> frame = length <= StackFrameLimit
            ? stackalloc byte[length]
            : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            Span<byte> remainder = WritePart(frame, encoding, purpose, purposeBytes);
            remainder = WritePart(remainder, encoding, scope, scopeBytes);
            remainder = WritePart(remainder, encoding, type, typeBytes);
            WritePart(remainder, encoding, value, valueBytes);
            HMACSHA256.HashData(key, frame, digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(frame);
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Write the existing big-endian length prefix and UTF-8 bytes directly into the MAC input.</summary>
    private static Span<byte> WritePart(Span<byte> destination, Encoding encoding, string value, int bytes)
    {
        BinaryPrimitives.WriteInt32BigEndian(destination, bytes);
        encoding.GetBytes(value.AsSpan(), destination.Slice(sizeof(int), bytes));
        return destination[(sizeof(int) + bytes)..];
    }

    /// <summary>Обнуляет собственную копию ключа. Не обещает стирание строк и чужих копий в памяти.</summary>
    public void Dispose() { lock (sync) { if (disposed) return; CryptographicOperations.ZeroMemory(key); disposed = true; } }
}

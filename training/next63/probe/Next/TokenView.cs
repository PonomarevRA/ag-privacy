using TokenRange = AgPrivacy.MicroPersonModel.TokenRange;

namespace AgPrivacy.Next;

/// <summary>Borrowed raw and lower-case views. The owner clears the pooled lowercase buffer.</summary>
internal readonly ref struct TokenSlice(int start, ReadOnlySpan<char> raw, ReadOnlySpan<char> lower)
{
    public int Start { get; } = start;
    public int Length => Word.Length;
    public ReadOnlySpan<char> Word { get; } = raw;
    public ReadOnlySpan<char> Lower { get; } = lower;
}

/// <summary>Shared, validated UTF-16 ranges for the BIO model and both window experts.</summary>
internal readonly ref struct TokenView
{
    private readonly ReadOnlySpan<char> raw;
    private readonly ReadOnlySpan<char> lower;
    private readonly ReadOnlySpan<TokenRange> ranges;
    public int Count => ranges.Length;

    public TokenSlice this[int i]
    {
        get
        {
            var range = ranges[i];
            var word = raw.Slice(range.Start, range.Length);
            return new TokenSlice(range.Start, word, lower.Slice(range.Start, range.Length));
        }
    }

    /// <summary>Consume the validated reader once. Only token positions in the lowercase buffer are initialized.</summary>
    public TokenView(ReadOnlySpan<char> text, Span<char> normalized, Span<TokenRange> buffer,
        scoped MicroPersonModel.TokenReader reader)
    {
        int count = 0;
        while (reader.TryRead(out var token))
        {
            var word = text.Slice(token.Start, token.Length);
            int written = word.ToLowerInvariant(normalized.Slice(token.Start, token.Length));
            if (written != token.Length) throw new InvalidOperationException("Unexpected token length.");
            buffer[count++] = token;
        }
        raw = text;
        lower = normalized;
        ranges = buffer[..count];
    }

    /// <summary>Write BIO ranges into caller storage sized for Count tokens and return the used length.</summary>
    public int Decode(MicroPersonModel model, Span<TokenRange> output) =>
        model.DecodePrepared(raw, ranges, lower, output);
}

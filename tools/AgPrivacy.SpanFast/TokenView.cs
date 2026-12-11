/// <summary>Borrowed raw and lower-case views. The owner clears the pooled lowercase buffer.</summary>
internal readonly ref struct TokenSlice(int start, ReadOnlySpan<char> raw, ReadOnlySpan<char> lower)
{
    public int Start { get; } = start;
    public int Length => Word.Length;
    public ReadOnlySpan<char> Word { get; } = raw;
    public ReadOnlySpan<char> Lower { get; } = lower;
}

/// <summary>Expose the same UTF-16 letter-or-digit runs as MicroPersonModel.Tokenize.</summary>
internal readonly ref struct TokenView
{
    private readonly ReadOnlySpan<char> raw;
    private readonly ReadOnlySpan<char> lower;
    private readonly ReadOnlySpan<Word> ranges;
    public int Count => ranges.Length;
    public TokenSlice this[int i]
    {
        get
        {
            var range=ranges[i];
            return new TokenSlice(range.Start,raw[range.Start..range.End],lower[range.Start..range.End]);
        }
    }

    /// <summary>The unchanged parent validates encoding, token length and count before this pass.</summary>
    public TokenView(ReadOnlySpan<char> text,Span<char> normalized,Span<Word> buffer)
    {
        int i=0,count=0;
        while(i<text.Length)
        {
            if(!char.IsLetterOrDigit(text[i])) { i++; continue; }
            int start=i++;
            while(i<text.Length && char.IsLetterOrDigit(text[i])) i++;
            int written=text[start..i].ToLowerInvariant(normalized[start..i]);
            if(written!=i-start) throw new InvalidOperationException("Unexpected token length.");
            buffer[count++]=new Word(start,i);
        }
        raw=text;
        lower=normalized;
        ranges=buffer[..count];
    }
}

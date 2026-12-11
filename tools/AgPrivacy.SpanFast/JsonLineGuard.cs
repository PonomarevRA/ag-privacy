using System.Text.Json;

/// <summary>Release only complete JSON objects from the research CLI. Do not forward torn fallback lines.</summary>
internal sealed class JsonLineGuard(Stream destination) : Stream
{
    // Applies to a single masked JSONL record. The number of records is unbounded.
    private const int MaxBytes = 1 << 20;
    private byte[] pending = new byte[4096];
    private int position;
    private bool failed;

    /// <summary>Keep even a split multibyte character private until the entire record parses.</summary>
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (failed) throw new InvalidDataException("Mixed output rejected.");
        while (!buffer.IsEmpty)
        {
            int lf = buffer.IndexOf((byte)'\n');
            int take = lf < 0 ? buffer.Length : lf + 1;
            if (take > MaxBytes - position)
            {
                failed = true;
                throw new InvalidDataException("Mixed output exceeds record limit.");
            }
            if (position + take > pending.Length)
            {
                var next = new byte[Math.Max(position + take, pending.Length * 2)];
                pending.AsSpan(0, position).CopyTo(next);
                Array.Clear(pending);
                pending = next;
            }
            buffer[..take].CopyTo(pending.AsSpan(position));
            position += take;
            if (lf >= 0) CompleteRecord();
            buffer = buffer[take..];
        }
    }

    /// <summary>Reject invalid records before the first byte reaches stdout, including during cleanup.</summary>
    public void CompleteRecord()
    {
        if (position == 0) return;
        failed = true;
        var data = pending.AsSpan(0, position);
        try
        {
            var reader = new Utf8JsonReader(data);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                throw new InvalidDataException("Mixed output rejected.");
            reader.Skip();
            if (reader.Read()) throw new InvalidDataException("Mixed output rejected.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Mixed output rejected.");
        }
        destination.Write(data);
        data.Clear();
        position = 0;
        failed = false;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    /// <summary>Discard unfinished output on exceptions. Ownership of stdout remains with the caller.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) Array.Clear(pending);
        base.Dispose(disposing);
    }

    public override void Flush() => destination.Flush();
    public override bool CanRead => false;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

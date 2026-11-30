namespace Bazaar.Server.Mail.BuiltIn.Net;

/// <summary>A line longer than the cap was read. The connection is closed; the bytes are never buffered further.</summary>
internal sealed class LineTooLongException(int limit) : IOException($"A line passed {limit} bytes.");

/// <summary>
/// Wraps a connection stream and enforces two hard limits on what the client sends, below the SMTP engine: no line longer than
/// <c>maxLine</c> bytes (RFC 5321 and 2822 cap, CRLF excluded), and no wait longer than <c>idle</c> for the next bytes. A client that
/// breaks either gets its connection closed, so a line without an end or a stalled sender cannot hold memory or a slot.
/// Writes pass through.
/// </summary>
internal sealed class LimitedStream(Stream inner, int maxLine, TimeSpan idle) : Stream
{
    private int _lineLength;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(idle);
        int read;
        try
        {
            read = await inner.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The client sent nothing within the idle limit.");
        }

        Scan(buffer.Span[..read]);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = inner.Read(buffer, offset, count);
        Scan(buffer.AsSpan(offset, read));
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        inner.WriteAsync(buffer, cancellationToken);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        inner.WriteAsync(buffer, offset, count, cancellationToken);

    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override void Flush() => inner.Flush();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Counts bytes since the last line feed. A CR before the LF is allowed on top of the cap.</summary>
    private void Scan(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            if (b == (byte)'\n')
            {
                _lineLength = 0;
                continue;
            }

            if (++_lineLength > maxLine + 1)
            {
                throw new LineTooLongException(maxLine);
            }
        }
    }
}

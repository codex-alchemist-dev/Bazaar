using System.Diagnostics;
using System.Text;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>A command line passed its cap. Nothing past the cap was kept; the session ends.</summary>
internal sealed class ImapLineTooLongException(int limit) : IOException($"An IMAP line passed {limit} bytes.");

/// <summary>
/// Reads command lines and literals from the client with hard caps. The only buffer is one fixed array, so a line without an end, a
/// literal that lies about its length and a client that never stops sending all cost the same bounded memory. A line over the cap
/// throws <see cref="ImapLineTooLongException"/>; a stalled client throws <see cref="TimeoutException"/>. Bytes the client sent past
/// the end of a line stay in the buffer for the next read (pipelining), and never grow it.
/// </summary>
internal sealed class ImapReader
{
    private readonly Stream _stream;
    private readonly int _maxLine;
    private readonly TimeSpan _partialWait;
    private readonly byte[] _buffer;
    private int _start;
    private int _end;

    public ImapReader(Stream stream, int maxLine, TimeSpan partialWait)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _stream = stream;
        _maxLine = maxLine;
        _partialWait = partialWait;
        // One line plus its CRLF plus room to read ahead: the buffer never grows past this.
        _buffer = new byte[(2 * maxLine) + 2];
    }

    /// <summary>The most bytes this reader ever held at once. Tests assert it stays inside the buffer.</summary>
    public int PeakBuffered { get; private set; }

    /// <summary>The fixed buffer size.</summary>
    public int Capacity => _buffer.Length;

    /// <summary>
    /// Reads one line without its line end (a bare LF is accepted). <paramref name="firstByteWait"/> bounds the wait for the first
    /// byte; once a line has started, the rest must arrive within the partial-command wait. Null at end of stream.
    /// </summary>
    public async Task<string?> ReadLineAsync(TimeSpan firstByteWait, CancellationToken ct)
    {
        Stopwatch? started = _end > _start ? Stopwatch.StartNew() : null;
        var scanned = 0;
        while (true)
        {
            var scanFrom = _start + scanned;
            var lf = Array.IndexOf(_buffer, (byte)'\n', scanFrom, _end - scanFrom);
            if (lf >= 0)
            {
                var length = lf - _start;
                if (length > 0 && _buffer[lf - 1] == (byte)'\r')
                {
                    length--;
                }

                if (length > _maxLine)
                {
                    throw new ImapLineTooLongException(_maxLine);
                }

                var line = Encoding.UTF8.GetString(_buffer, _start, length);
                _start = lf + 1;
                return line;
            }

            // No line end yet. More than a line's worth (plus its CR) without one is over the cap.
            if (_end - _start > _maxLine + 1)
            {
                throw new ImapLineTooLongException(_maxLine);
            }

            scanned = _end - _start;
            if (!await FillAsync(started is null ? firstByteWait : Remaining(started), ct).ConfigureAwait(false))
            {
                // Closed. A half line is dropped, never run.
                return null;
            }

            started ??= Stopwatch.StartNew();
        }
    }

    /// <summary>Reads exactly <paramref name="count"/> bytes (at most the literal cap, checked by the caller), within the partial wait.</summary>
    public async Task<byte[]> ReadExactAsync(int count, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var result = new byte[count];
        var filled = 0;
        var started = Stopwatch.StartNew();
        while (filled < count)
        {
            if (_end > _start)
            {
                var take = Math.Min(count - filled, _end - _start);
                Buffer.BlockCopy(_buffer, _start, result, filled, take);
                _start += take;
                filled += take;
                continue;
            }

            if (!await FillAsync(Remaining(started), ct).ConfigureAwait(false))
            {
                throw new IOException("The client closed in the middle of a literal.");
            }
        }

        return result;
    }

    private TimeSpan Remaining(Stopwatch started)
    {
        var left = _partialWait - started.Elapsed;
        return left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
    }

    /// <summary>Reads more bytes into the buffer. False at end of stream. Compacts first, so the buffer never needs to grow.</summary>
    private async Task<bool> FillAsync(TimeSpan wait, CancellationToken ct)
    {
        if (_start > 0)
        {
            if (_end > _start)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
            }

            _end -= _start;
            _start = 0;
        }

        if (_end >= _buffer.Length)
        {
            // Full with no complete line: the line is over the cap.
            throw new ImapLineTooLongException(_maxLine);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(wait);
        int read;
        try
        {
            read = await _stream.ReadAsync(_buffer.AsMemory(_end), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The client sent nothing within the wait.");
        }

        if (read == 0)
        {
            return false;
        }

        _end += read;
        PeakBuffered = Math.Max(PeakBuffered, _end - _start);
        return true;
    }
}

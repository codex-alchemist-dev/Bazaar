using System.Text;

namespace Bazaar.Server.Mail.BuiltIn.Imap;

/// <summary>
/// Writes server replies. Text lines collect in one pending string and go out in a single write at the next flush; message bytes
/// go out in chunks of at most 64 KiB, each with its own write timeout, so a client that stops reading cannot hold a session past
/// <see cref="BuiltInMailFloors.ImapWriteTimeout"/>.
/// </summary>
internal sealed class ImapWriter(Stream stream, TimeSpan writeTimeout)
{
    private const int _chunk = 64 * 1024;
    private readonly StringBuilder _pending = new();

    /// <summary>Queues text without a line end.</summary>
    public void Raw(string text) => _pending.Append(text);

    /// <summary>Queues one line (CRLF added).</summary>
    public void Line(string text) => _pending.Append(text).Append("\r\n");

    /// <summary>Flushes when a lot of text is queued, so a long listing does not pile up.</summary>
    public Task FlushIfLargeAsync(CancellationToken ct) => _pending.Length > _chunk ? FlushAsync(ct) : Task.CompletedTask;

    /// <summary>Sends everything queued.</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        if (_pending.Length == 0)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(_pending.ToString());
        _pending.Clear();
        await WriteChunksAsync(bytes, ct).ConfigureAwait(false);
    }

    /// <summary>Sends queued text, then these bytes (a literal body).</summary>
    public async Task WriteBytesAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        await FlushAsync(ct).ConfigureAwait(false);
        await WriteChunksAsync(bytes, ct).ConfigureAwait(false);
    }

    private async Task WriteChunksAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        while (!bytes.IsEmpty)
        {
            var take = bytes[..Math.Min(_chunk, bytes.Length)];
            bytes = bytes[take.Length..];
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(writeTimeout);
            try
            {
                await stream.WriteAsync(take, cts.Token).ConfigureAwait(false);
                await stream.FlushAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("The client did not read within the write limit.");
            }
        }
    }
}

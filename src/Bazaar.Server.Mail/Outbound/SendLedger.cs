using System.Collections.Concurrent;

namespace Bazaar.Server.Mail;

/// <summary>
/// In-memory <see cref="ISendLedger"/>. Remembers receipts by idempotency key so a repeated key returns the first receipt
/// without sending again. The durable copy is mail_outbound (doc 22); a durable ledger replaces this one behind the same seam.
/// </summary>
public sealed class SendLedger(IEnumerable<IMailSendGate>? gates = null) : ISendLedger
{
    private readonly IMailSendGate[] _gates = gates is null ? [] : [.. gates];
    private readonly ConcurrentDictionary<string, SendReceipt> _receipts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<SendReceipt>>> _inFlight = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public SendReceipt? Find(string key) =>
        _receipts.TryGetValue(key, out var receipt) ? receipt with { AlreadySent = true } : null;

    /// <inheritdoc />
    public SendReceipt Record(SendReceipt receipt) => _receipts.GetOrAdd(receipt.IdempotencyKey, receipt);

    /// <inheritdoc />
    public async Task<SendReceipt> SendOnceAsync(string key, Func<CancellationToken, Task<SendReceipt>> send, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(send);
        if (Find(key) is { } prior) return prior;

        // The first caller's send is shared. It does not observe a waiter's token, so one caller giving up cannot cancel the send for the rest.
        var created = false;
        var flight = _inFlight.GetOrAdd(key, _ =>
        {
            created = true;
            return new Lazy<Task<SendReceipt>>(() => RunAsync(key, send, ct));
        });

        var receipt = await flight.Value.WaitAsync(ct);
        return created ? receipt : receipt with { AlreadySent = true };
    }

    private async Task<SendReceipt> RunAsync(string key, Func<CancellationToken, Task<SendReceipt>> send, CancellationToken ct)
    {
        try
        {
            // A caller that passed the Find above can reach here after an earlier flight finished and left the map. The receipt is
            // already recorded then, and sending again would send twice.
            if (_receipts.TryGetValue(key, out var existing)) return existing with { AlreadySent = true };

            // A held send is not sent and records nothing, so a retry with the same key sends it once the gate opens.
            foreach (var gate in _gates)
            {
                if (!await gate.MaySendAsync(ct)) throw new MailSendHeldException();
            }

            var receipt = await send(ct);
            return Record(receipt with { IdempotencyKey = key, AlreadySent = false });
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }
}

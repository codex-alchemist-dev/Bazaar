using System.Collections.Concurrent;

namespace Bazaar.Server.Mail;

/// <summary>
/// In-memory <see cref="ISendLedger"/>. Remembers receipts by idempotency key so a repeated key returns the first receipt
/// without sending again. The durable copy is mail_outbound (doc 22); a durable ledger replaces this one behind the same seam.
/// </summary>
public sealed class SendLedger : ISendLedger
{
    private readonly ConcurrentDictionary<string, SendReceipt> _receipts = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public SendReceipt? Find(string key) =>
        _receipts.TryGetValue(key, out var receipt) ? receipt with { AlreadySent = true } : null;

    /// <inheritdoc />
    public SendReceipt Record(SendReceipt receipt) => _receipts.GetOrAdd(receipt.IdempotencyKey, receipt);
}

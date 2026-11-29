namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>
/// The audit chain's append point. Implementations append in arrival order and dedupe on the write id
/// atomically with the append.
/// </summary>
public interface IAuditActionSink
{
    /// <summary>
    /// Appends one client action. Returns its arrival position (1, 2, ...), or null when this write id
    /// was already appended.
    /// </summary>
    ValueTask<long?> TryAppendAsync(Guid writeId, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);
}

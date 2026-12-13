namespace Bazaar.Server.Constellation.Memory.Write;

/// <summary>
/// Durable record of queued memory writes, so a restart between enqueue and flush loses nothing.
/// The Postgres table (<c>memory_spool</c>) implements this later.
/// </summary>
public interface IMemorySpool
{
    /// <summary>Stores one write before the queue accepts it.</summary>
    Task AppendAsync(MemoryWriteItem item, CancellationToken ct);

    /// <summary>Removes writes that have been committed.</summary>
    Task RemoveAsync(IReadOnlyCollection<Guid> writeIds, CancellationToken ct);

    /// <summary>Returns every stored write in insertion order.</summary>
    Task<IReadOnlyList<MemoryWriteItem>> ReadAllAsync(CancellationToken ct);

    /// <summary>
    /// Sets writes aside that the Vault can never commit. A quarantined write is kept (never deleted) with its reason, no longer
    /// returned by <see cref="ReadAllAsync"/>, and listed by <see cref="ReadQuarantinedAsync"/>.
    /// </summary>
    Task QuarantineAsync(IReadOnlyCollection<Guid> writeIds, string reason, CancellationToken ct);

    /// <summary>Returns every quarantined write with its reason, in insertion order.</summary>
    Task<IReadOnlyList<QuarantinedMemoryWrite>> ReadQuarantinedAsync(CancellationToken ct);
}

/// <summary>A write set aside because the Vault can never commit it, with the reason.</summary>
/// <param name="Item">The write as it was spooled.</param>
/// <param name="Reason">Why it was set aside.</param>
public sealed record QuarantinedMemoryWrite(MemoryWriteItem Item, string Reason);

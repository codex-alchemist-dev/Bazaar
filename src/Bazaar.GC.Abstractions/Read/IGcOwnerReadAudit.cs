using Bazaar.Contracts.Gc;

namespace Bazaar.Server.Gc.Read;

/// <summary>
/// Told by <see cref="IGcReadAccess"/> when the owner is granted a read of a DM the owner is not a member of (docs/design/01-gc-data-model.md,
/// GC metadata and the DM owner-read flow). The owner reads every DM without a request; each such read is audited
/// (<c>dm.owner_read</c>) before the grant is returned. Every read path asks <see cref="IGcReadAccess"/>, so this is the one place the rule
/// holds for GC read, history, stream, search, export and the other readers. The implementation lives in the GC metadata module; the GC log
/// module declares only the port, so it has no feature code.
/// </summary>
public interface IGcOwnerReadAudit
{
    /// <summary>Records one owner read of <paramref name="gcId"/>. Completes before the caller returns the grant.</summary>
    ValueTask RecordOwnerReadAsync(Guid gcId, GcPrincipal owner, CancellationToken ct);
}

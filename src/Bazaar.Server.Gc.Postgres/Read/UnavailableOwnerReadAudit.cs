using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// The <see cref="IGcOwnerReadAudit"/> used when no module supplies one: it refuses, so an owner read of a DM never returns a grant
/// without its audit entry (fail closed; doc 01, DM owner-read flow). The GC metadata module replaces it.
/// </summary>
public sealed class UnavailableOwnerReadAudit : IGcOwnerReadAudit
{
    /// <inheritdoc />
    public ValueTask RecordOwnerReadAsync(Guid gcId, GcPrincipal owner, CancellationToken ct) =>
        throw new InvalidOperationException("No DM owner-read audit is installed, so the owner read of a DM is refused.");
}

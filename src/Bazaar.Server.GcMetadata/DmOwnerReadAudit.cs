using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Read;

namespace Bazaar.Server.GcMetadata;

/// <summary>
/// The <see cref="IGcOwnerReadAudit"/> of the DM owner-read flow (docs/design/01-gc-data-model.md). The GC read gate calls it for every
/// owner read of a DM the owner is not a member of, and it hands the read to <see cref="IDmReadAuthorizer"/>, which writes the
/// <c>dm.owner_read</c> audit entry before returning. A read that the authorizer does not allow as an owner read throws, so the grant is
/// never returned without its audit entry (fail closed).
/// </summary>
public sealed class DmOwnerReadAudit(IDmReadAuthorizer authorizer) : IGcOwnerReadAudit
{
    /// <inheritdoc />
    public async ValueTask RecordOwnerReadAsync(Guid gcId, GcPrincipal owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var decision = await authorizer.AuthorizeReadAsync(new DmActor(owner.Id, owner.Kind), gcId, ct).ConfigureAwait(false);
        if (!decision.Allowed)
            throw new InvalidOperationException($"The owner read of DM {gcId:D} was not authorized, so no grant is returned.");
    }
}

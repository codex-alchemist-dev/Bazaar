using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gc.Refs;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>Writes an agent post's attachments through <see cref="IEntryRefStore"/> (docs/design/93, section 10 [PROPOSED]; doc 01, "Posting attachments and references"). A blob is not attachable by an agent.</summary>
public sealed class EntryRefAgentPostWriter(IServiceProvider services) : IAgentPostRefWriter
{
    /// <inheritdoc />
    public async Task<bool> WriteAsync(Guid gcId, long seq, AgentPostRef reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!EntryRefKinds.IsKnown(reference.Kind) || reference.Kind == EntryRefKinds.Blob || string.IsNullOrWhiteSpace(reference.Id))
        {
            return false;
        }

        // Resolved on first use, so a host that never attaches anything needs no column sealer for it.
        var store = (IEntryRefStore?)services.GetService(typeof(IEntryRefStore)) ?? throw new InvalidOperationException("No entry reference store is registered.");
        await store.InsertAsync(new EntryRef(gcId, seq, reference.Kind, reference.Id, string.IsNullOrWhiteSpace(reference.SnapshotJson) ? "{}" : reference.SnapshotJson), cancellationToken).ConfigureAwait(false);
        return true;
    }
}

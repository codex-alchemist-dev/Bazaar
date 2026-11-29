using Bazaar.Contracts.Graph;
using Bazaar.Server.Vault.Index;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// The graph the Constellation lays out, read from one Vault's index (doc 19: the Vault and the Constellation are two views of one
/// knowledge graph). Nodes are the Vault documents, keyed by their stable <c>doc_id</c>. Edges are the resolved wiki-links between them.
/// Postgres only indexes the Vault, so this reads the index and never the Markdown files.
/// </summary>
/// <remarks>
/// This source is global to the Vault. It does not filter by viewer: per-viewer access belongs to the caller that wraps it, so the
/// snapshot stays the same for every reader and the layout stays deterministic.
/// </remarks>
public sealed class VaultGraphSource(IVaultGraphIndex index, Guid vaultId) : IConstellationGraphSource
{
    /// <summary>Reads the Vault index and builds the graph. Reads all documents on each call; the layout cache keys on the version.</summary>
    public async Task<GraphSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var entries = await index.ListEntriesAsync(vaultId, cancellationToken).ConfigureAwait(false);
        var links = await index.ListResolvedLinksAsync(vaultId, cancellationToken).ConfigureAwait(false);
        return VaultGraphProjection.Build(entries.Select(entry => entry.DocId), links);
    }
}

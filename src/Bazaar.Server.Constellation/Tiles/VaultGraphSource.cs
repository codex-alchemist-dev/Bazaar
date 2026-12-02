using Bazaar.Contracts.Graph;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Search;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// The graph the Constellation lays out, read from one Vault's index (doc 19: the Vault and the Constellation are two views of one
/// knowledge graph). Nodes are the Vault documents, keyed by their stable <c>doc_id</c>. Edges are the resolved wiki-links between them.
/// Postgres only indexes the Vault, so this reads the index and never the Markdown files.
/// </summary>
/// <remarks>
/// The projection is per viewer (doc 19, "Visibility"). The viewer's documents are chosen by <see cref="IVaultGraphIndex"/> with the
/// Vault's own access clause, the one search uses, so there is no second rule. Edges are kept only when both ends are readable:
/// <see cref="VaultGraphProjection.Build"/> drops a link whose target is not among the nodes. The version hashes the visible nodes
/// and edges only. The parameterless overload is the owner's view and must not be served to anyone else.
/// </remarks>
public sealed class VaultGraphSource(IVaultGraphIndex index, Guid vaultId) : IConstellationGraphSource
{
    /// <summary>The owner's view: every document. The layout cache keys on the version.</summary>
    public Task<GraphSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        GetSnapshotAsync(GraphViewer.Owner, cancellationToken);

    /// <summary>Reads the Vault index and builds the graph this viewer may read.</summary>
    public async Task<GraphSnapshot> GetSnapshotAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var caller = viewer.IsOwner
            ? VaultCaller.Owner
            : new VaultCaller(IsOwner: false, viewer.AgentOwner) { Projects = viewer.Projects.ToHashSet(StringComparer.Ordinal) };
        var docIds = await index.ListReadableDocIdsAsync(vaultId, caller, cancellationToken).ConfigureAwait(false);
        var links = await index.ListResolvedLinksAsync(vaultId, cancellationToken).ConfigureAwait(false);
        var snapshot = VaultGraphProjection.Build(docIds, links);

        // Titles for the nodes the viewer may read (the same ids; no title of a hidden note is read into the answer).
        var visible = snapshot.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var titles = (await index.ListEntriesAsync(vaultId, cancellationToken).ConfigureAwait(false))
            .Where(e => !string.IsNullOrWhiteSpace(e.Title) && visible.Contains(e.DocId.ToString("D")))
            .ToDictionary(e => e.DocId.ToString("D"), e => e.Title!, StringComparer.Ordinal);
        return titles.Count == 0
            ? snapshot
            : snapshot with { Nodes = [.. snapshot.Nodes.Select(n => titles.TryGetValue(n.Id, out var title) ? n with { Label = title } : n)] };
    }
}

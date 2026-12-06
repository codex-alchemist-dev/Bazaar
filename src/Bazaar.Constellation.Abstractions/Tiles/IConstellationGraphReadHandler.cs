using Bazaar.Contracts.Graph;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// One viewer's read of the graph for the pane's first paint (doc 19, "Graph read route"). <see cref="ClustersOnly"/> is true when the
/// readable graph is above the node cap; <see cref="Nodes"/> and <see cref="Edges"/> are then empty and <see cref="NodeCount"/> says how
/// large the graph is. <see cref="GraphVersion"/> is the version tiles for the same viewer carry.
/// </summary>
public sealed record ConstellationGraphRead(long GraphVersion, bool ClustersOnly, int NodeCount, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges);

/// <summary>The handler behind <c>POST /constellation/graph</c>. It reads the same per-viewer snapshot the tile route lays out.</summary>
public interface IConstellationGraphReadHandler
{
    /// <summary>The graph one viewer may read, or the clusters-only answer when it is above the node cap.</summary>
    Task<ConstellationGraphRead> ReadAsync(GraphViewer viewer, CancellationToken cancellationToken = default);
}

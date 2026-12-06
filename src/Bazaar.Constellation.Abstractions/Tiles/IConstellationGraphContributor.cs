using Bazaar.Contracts.Graph;

namespace Bazaar.Server.Constellation.Tiles;

/// <summary>
/// The nodes and edges one source feature adds to the Constellation graph (doc 19, Data and interfaces).
/// </summary>
public sealed record GraphContribution(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges)
{
    /// <summary>A contribution with nothing in it.</summary>
    public static GraphContribution Empty { get; } = new([], []);
}

/// <summary>
/// A source feature's seam into the Constellation graph (doc 19: gc, task, pr, commit, branch and screenshot nodes, and the
/// <c>mentions</c>, <c>implements</c>, <c>parent</c> and <c>merges</c> edges). Each feature (GC, Kanban, the PR feed, the Git DAG
/// index, attachments) implements this in its own module and registers it; the Constellation merges every registered contributor
/// and references none of their implementations.
/// </summary>
/// <remarks>
/// A contributor applies its own visibility rule for the viewer (doc 19, "Visibility"; for example a DM node is visible to its
/// members and the owner only) and returns only what that viewer may read. An edge whose end is not in the merged graph is
/// dropped by the merge, so a contributor never leaks a node by linking to it.
/// </remarks>
public interface IConstellationGraphContributor
{
    /// <summary>The nodes and edges this source offers the viewer.</summary>
    Task<GraphContribution> GetContributionAsync(GraphViewer viewer, CancellationToken cancellationToken = default);
}

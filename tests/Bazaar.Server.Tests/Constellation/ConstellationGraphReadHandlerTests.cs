using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;

namespace Bazaar.Server.Tests.Constellation;

/// <summary>The graph read handler (doc 19, "Graph read route"): the viewer's projection, capped at the node cap. Pure.</summary>
public sealed class ConstellationGraphReadHandlerTests
{
    private sealed class Source(GraphSnapshot owner) : IConstellationGraphSource
    {
        public GraphViewer? LastViewer { get; private set; }

        public Task<GraphSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult(owner);

        public Task<GraphSnapshot> GetSnapshotAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
        {
            LastViewer = viewer;
            return Task.FromResult(viewer.IsOwner ? owner : new GraphSnapshot(owner.GraphVersion, [owner.Nodes[0]], []));
        }
    }

    private static GraphSnapshot Graph(int nodes) => new(
        9,
        [.. Enumerable.Range(0, nodes).Select(i => new GraphNode($"n{i}"))],
        nodes > 1 ? [new GraphEdge("n0", "n1")] : []);

    [Fact]
    public async Task A_graph_under_the_cap_returns_its_nodes_and_edges_with_the_version()
    {
        var handler = new ConstellationGraphReadHandler(new Source(Graph(3)), 10);

        var read = await handler.ReadAsync(GraphViewer.Owner, TestContext.Current.CancellationToken);

        Assert.False(read.ClustersOnly);
        Assert.Equal(9, read.GraphVersion);
        Assert.Equal(3, read.Nodes.Count);
        Assert.Single(read.Edges);
    }

    [Fact]
    public async Task A_graph_over_the_cap_returns_the_count_only()
    {
        var handler = new ConstellationGraphReadHandler(new Source(Graph(5)), 4);

        var read = await handler.ReadAsync(GraphViewer.Owner, TestContext.Current.CancellationToken);

        Assert.True(read.ClustersOnly);
        Assert.Equal(5, read.NodeCount);
        Assert.Empty(read.Nodes);
        Assert.Empty(read.Edges);
    }

    [Fact]
    public async Task A_viewer_gets_the_viewers_projection_not_the_owners()
    {
        var source = new Source(Graph(3));
        var handler = new ConstellationGraphReadHandler(source, 10);
        var agent = new GraphViewer(IsOwner: false, AgentOwner: "agent-1");

        var read = await handler.ReadAsync(agent, TestContext.Current.CancellationToken);

        Assert.Equal(agent, source.LastViewer);
        Assert.Single(read.Nodes);
        Assert.Empty(read.Edges);
    }
}

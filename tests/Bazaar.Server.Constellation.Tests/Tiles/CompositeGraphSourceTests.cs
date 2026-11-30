using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;

namespace Bazaar.Server.Constellation.Tests.Tiles;

public class CompositeGraphSourceTests
{
    private static readonly GraphSnapshot _vault = new(1, [new GraphNode("doc", GraphNodeKind.Vault)], []);

    [Fact]
    public async Task With_no_contributors_the_base_graph_is_returned_unchanged()
    {
        var source = new CompositeGraphSource(new Base(_vault), []);

        Assert.Same(_vault, await source.GetSnapshotAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Contributed_node_kinds_and_edge_kinds_are_merged_with_the_vault()
    {
        var gc = new Contributor(new GraphContribution(
            [new GraphNode("gc1", GraphNodeKind.Gc), new GraphNode("gc0", GraphNodeKind.Gc)],
            [new GraphEdge("gc1", "gc0", GraphEdgeKind.Parent), new GraphEdge("gc1", "doc", GraphEdgeKind.Mentions)]));
        var work = new Contributor(new GraphContribution(
            [new GraphNode("t1", GraphNodeKind.Task), new GraphNode("o/r#1", GraphNodeKind.Pr)],
            [new GraphEdge("o/r#1", "t1", GraphEdgeKind.Implements)]));
        var git = new Contributor(new GraphContribution(
            [new GraphNode("c2", GraphNodeKind.Commit), new GraphNode("c1", GraphNodeKind.Commit), new GraphNode("main", GraphNodeKind.Branch), new GraphNode("a1", GraphNodeKind.Screenshot)],
            [new GraphEdge("c1", "c2", GraphEdgeKind.Merges)]));

        var snapshot = await new CompositeGraphSource(new Base(_vault), [gc, work, git]).GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a1", "c1", "c2", "doc", "gc0", "gc1", "main", "o/r#1", "t1"], snapshot.Nodes.Select(n => n.Id));
        Assert.Contains(snapshot.Nodes, n => n is { Id: "main", Kind: GraphNodeKind.Branch });
        Assert.Contains(snapshot.Nodes, n => n is { Id: "a1", Kind: GraphNodeKind.Screenshot });
        Assert.Equal(
            [GraphEdgeKind.Merges, GraphEdgeKind.Mentions, GraphEdgeKind.Parent, GraphEdgeKind.Implements],
            snapshot.Edges.Select(e => e.Kind));
    }

    [Fact]
    public async Task An_edge_to_a_node_nobody_offered_is_dropped()
    {
        var gc = new Contributor(new GraphContribution([new GraphNode("gc1", GraphNodeKind.Gc)], [new GraphEdge("gc1", "secret", GraphEdgeKind.Mentions), new GraphEdge("gc1", "gc1", GraphEdgeKind.Parent)]));

        var snapshot = await new CompositeGraphSource(new Base(_vault), [gc]).GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.Empty(snapshot.Edges);
    }

    [Fact]
    public async Task A_failing_contributor_is_skipped_and_the_rest_still_show()
    {
        var good = new Contributor(new GraphContribution([new GraphNode("t1", GraphNodeKind.Task)], []));

        var snapshot = await new CompositeGraphSource(new Base(_vault), [new Throwing(), good]).GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["doc", "t1"], snapshot.Nodes.Select(n => n.Id));
    }

    [Fact]
    public async Task The_version_changes_when_only_a_kind_changes()
    {
        var a = new Contributor(new GraphContribution([new GraphNode("x", GraphNodeKind.Task)], []));
        var b = new Contributor(new GraphContribution([new GraphNode("x", GraphNodeKind.Pr)], []));

        var first = await new CompositeGraphSource(new Base(_vault), [a]).GetSnapshotAsync(TestContext.Current.CancellationToken);
        var second = await new CompositeGraphSource(new Base(_vault), [b]).GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(first.GraphVersion, second.GraphVersion);
    }

    [Fact]
    public async Task Each_contributor_receives_the_viewer_so_it_can_apply_its_own_visibility()
    {
        var seen = new List<GraphViewer>();
        var contributor = new Contributor(GraphContribution.Empty, seen.Add);
        var agent = new GraphViewer(false, "agent:1");

        await new CompositeGraphSource(new Base(_vault), [contributor]).GetSnapshotAsync(agent, TestContext.Current.CancellationToken);

        Assert.Equal(agent, Assert.Single(seen));
    }

    private sealed class Base(GraphSnapshot snapshot) : IConstellationGraphSource
    {
        public Task<GraphSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) => Task.FromResult(snapshot);

        public Task<GraphSnapshot> GetSnapshotAsync(GraphViewer viewer, CancellationToken cancellationToken = default) => Task.FromResult(snapshot);
    }

    private sealed class Contributor(GraphContribution contribution, Action<GraphViewer>? onCall = null) : IConstellationGraphContributor
    {
        public Task<GraphContribution> GetContributionAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
        {
            onCall?.Invoke(viewer);
            return Task.FromResult(contribution);
        }
    }

    private sealed class Throwing : IConstellationGraphContributor
    {
        public Task<GraphContribution> GetContributionAsync(GraphViewer viewer, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("source down");
    }
}

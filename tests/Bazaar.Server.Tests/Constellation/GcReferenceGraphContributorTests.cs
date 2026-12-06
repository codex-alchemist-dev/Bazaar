using Bazaar.Contracts.Graph;
using Bazaar.Server.Gc.Postgres;

namespace Bazaar.Server.Tests.Constellation;

/// <summary>Screenshot and mentions graph relations (doc 19, PROPOSED), tested without a database on the pure builder.</summary>
public sealed class GcReferenceGraphContributorTests
{
    private static readonly Guid _gcA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _gcB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public void Image_blob_becomes_a_screenshot_node_with_a_parent_edge_to_its_gc()
    {
        var result = GcReferenceGraphContributor.Build([(_gcA, "blob", "abcdef0123456789abcd", "image/png")]);

        var node = Assert.Single(result.Nodes);
        Assert.Equal(GraphNodeKind.Screenshot, node.Kind);
        Assert.Equal("abcdef012345", node.Label);
        Assert.Equal(new GraphEdge("abcdef0123456789abcd", _gcA.ToString("D"), GraphEdgeKind.Parent), Assert.Single(result.Edges));
    }

    [Fact]
    public void Same_image_in_two_gcs_is_one_node_with_two_edges()
    {
        var result = GcReferenceGraphContributor.Build(
            [(_gcA, "blob", "h1", "image/png"), (_gcB, "blob", "h1", "image/jpeg")]);

        Assert.Single(result.Nodes);
        Assert.Equal(2, result.Edges.Count);
    }

    [Fact]
    public void Non_image_and_untyped_blobs_make_no_node()
    {
        var result = GcReferenceGraphContributor.Build([(_gcA, "blob", "h1", "application/pdf"), (_gcA, "blob", "h2", null)]);

        Assert.Empty(result.Nodes);
        Assert.Empty(result.Edges);
    }

    [Fact]
    public void Pr_task_vault_and_gc_references_become_mentions_edges_and_decisions_do_not()
    {
        var result = GcReferenceGraphContributor.Build(
        [
            (_gcA, "pr", "o/r#1", null),
            (_gcA, "task", "t1", null),
            (_gcA, "vault_doc", "d1", null),
            (_gcA, "gc", _gcB.ToString("D"), null),
            (_gcA, "decision", "x", null),
        ]);

        Assert.Empty(result.Nodes);
        Assert.Equal(4, result.Edges.Count);
        Assert.All(result.Edges, e => Assert.Equal(GraphEdgeKind.Mentions, e.Kind));
    }
}

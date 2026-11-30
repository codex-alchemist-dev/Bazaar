using Bazaar.Contracts.Graph;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Tests.Constellation;

/// <summary>The GC and Kanban graph contributors (doc 19, Data and interfaces) on real PostgreSQL, with the visibility rules of doc 19.</summary>
public sealed class GraphContributorTests(ConstellationDb db) : IClassFixture<ConstellationDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static GraphViewer Agent(Guid id) => new(IsOwner: false, AgentOwner: "agent:" + id.ToString("D"));

    private static string Id(Guid id) => id.ToString("D");

    [Fact]
    public async Task A_member_sees_their_gcs_and_never_the_thinking_gc()
    {
        SkipWithoutDatabase();
        var s = await ConstellationSeed.InsertAsync(db.DataSource);

        var part = await new GcGraphContributor(db.DataSource).GetContributionAsync(Agent(s.AgentA), Ct);

        Assert.Contains(part.Nodes, n => n.Id == Id(s.GeneralGc) && n.Kind == GraphNodeKind.Gc);
        Assert.Contains(part.Nodes, n => n.Id == Id(s.DmGc));
        Assert.DoesNotContain(part.Nodes, n => n.Id == Id(s.ThinkingGc));
        Assert.DoesNotContain(part.Edges, e => e.From == Id(s.ThinkingGc));
    }

    [Fact]
    public async Task A_dm_is_hidden_from_non_members_but_not_from_the_owner()
    {
        SkipWithoutDatabase();
        var s = await ConstellationSeed.InsertAsync(db.DataSource);
        var contributor = new GcGraphContributor(db.DataSource);

        var outsider = await contributor.GetContributionAsync(Agent(s.Outsider), Ct);
        var owner = await contributor.GetContributionAsync(GraphViewer.Owner, Ct);

        Assert.DoesNotContain(outsider.Nodes, n => n.Id == Id(s.DmGc));
        Assert.Contains(owner.Nodes, n => n.Id == Id(s.DmGc));
    }

    [Fact]
    public async Task Tasks_follow_origin_gc_membership_and_blocked_cards_depend_on_their_blockers()
    {
        SkipWithoutDatabase();
        var s = await ConstellationSeed.InsertAsync(db.DataSource);
        var contributor = new KanbanGraphContributor(db.DataSource);

        var member = await contributor.GetContributionAsync(Agent(s.AgentA), Ct);
        var outsider = await contributor.GetContributionAsync(Agent(s.Outsider), Ct);

        Assert.Contains(member.Nodes, n => n.Id == Id(s.BlockedTask) && n.Kind == GraphNodeKind.Task);
        Assert.Contains(member.Edges, e => e.From == Id(s.BlockedTask) && e.To == Id(s.BlockerTask) && e.Kind == GraphEdgeKind.DependsOn);
        Assert.DoesNotContain(outsider.Nodes, n => n.Id == Id(s.BlockedTask));
    }

    [Fact]
    public async Task A_pr_linked_to_a_task_becomes_a_pr_node_that_implements_it()
    {
        SkipWithoutDatabase();
        var s = await ConstellationSeed.InsertAsync(db.DataSource);
        var pr = $"o/r#{Random.Shared.Next(1, int.MaxValue)}";
        await using (var cmd = db.DataSource.CreateCommand("INSERT INTO task_links (task_id, kind, ref) VALUES ($1, 'pr', $2)"))
        {
            cmd.Parameters.AddWithValue(s.BlockedTask);
            cmd.Parameters.AddWithValue(pr);
            await cmd.ExecuteNonQueryAsync(Ct);
        }

        var part = await new KanbanGraphContributor(db.DataSource).GetContributionAsync(GraphViewer.Owner, Ct);

        Assert.Contains(part.Nodes, n => n.Id == pr && n.Kind == GraphNodeKind.Pr);
        Assert.Contains(part.Edges, e => e.From == pr && e.To == Id(s.BlockedTask) && e.Kind == GraphEdgeKind.Implements);
    }
}

/// <summary>The contributors' no-database behaviour: a viewer with no identity reads nothing and no query runs.</summary>
public sealed class GraphContributorNoIdentityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_viewer_with_no_agent_identity_sees_nothing_without_a_query()
    {
        var source = NpgsqlDataSource.Create("Host=invalid.invalid");
        var viewer = new GraphViewer(IsOwner: false, AgentOwner: null);

        var gc = await new GcGraphContributor(source).GetContributionAsync(viewer, Ct);
        var kanban = await new KanbanGraphContributor(source).GetContributionAsync(viewer, Ct);

        Assert.Empty(gc.Nodes);
        Assert.Empty(kanban.Nodes);
        Assert.Empty(kanban.Edges);
    }

    [Fact]
    public void The_agent_id_is_read_from_the_agent_prefix_and_only_from_it()
    {
        var id = Guid.CreateVersion7();

        Assert.True(GraphViewerPrincipal.TryGetAgentId(new GraphViewer(false, "agent:" + id.ToString("D")), out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(GraphViewerPrincipal.TryGetAgentId(GraphViewer.Owner, out _));
        Assert.False(GraphViewerPrincipal.TryGetAgentId(new GraphViewer(false, "agent:not-a-guid"), out _));
    }
}

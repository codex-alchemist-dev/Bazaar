using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Kanban.Data;

/// <summary>An agent's own open cards (docs/design/12, "Own open cards" [PROPOSED]): owner, open states, display order and the cut.</summary>
public sealed class AgentCardReaderTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private async Task<Guid> InsertAsync(Guid gc, string title, string state, Guid? owner)
    {
        var id = Guid.CreateVersion7();
        await using var cmd = db.DataSource.CreateCommand(
            "INSERT INTO tasks (id, project_id, title, state, origin_gc_id, owner_agent_id) VALUES ($1, $2, $3, $4, $5, $6)");
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(Guid.CreateVersion7());
        cmd.Parameters.AddWithValue(title);
        cmd.Parameters.AddWithValue(state);
        cmd.Parameters.AddWithValue(gc);
        cmd.Parameters.AddWithValue(owner is null ? DBNull.Value : owner.Value);
        await cmd.ExecuteNonQueryAsync(Ct);
        return id;
    }

    [Fact]
    public async Task Lists_only_the_agents_open_cards_in_display_order()
    {
        SkipWithoutDatabase();
        var (gc, _) = await db.CreateGcWithMessageAsync();
        var me = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await InsertAsync(gc, "backlog", "backlog", me);
        await InsertAsync(gc, "ready", "ready", me);
        await InsertAsync(gc, "review", "review", me);
        await InsertAsync(gc, "working", "in_progress", me);
        await InsertAsync(gc, "finished", "done", me);
        await InsertAsync(gc, "theirs", "in_progress", other);
        await InsertAsync(gc, "nobody", "ready", null);

        var cards = await RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared).ListOpenAsync(me, 10, Ct);

        Assert.Equal(["working", "review", "ready", "backlog"], cards.Select(c => c.Title).ToArray());
        Assert.All(cards, c => Assert.Equal(gc, c.OriginGcId));
    }

    [Fact]
    public async Task The_cut_keeps_the_first_cards_in_display_order()
    {
        SkipWithoutDatabase();
        var (gc, _) = await db.CreateGcWithMessageAsync();
        var me = Guid.CreateVersion7();
        await InsertAsync(gc, "ready", "ready", me);
        await InsertAsync(gc, "working", "in_progress", me);

        var cards = await RyuseiFudaPostgresFactory.CreateTaskService(db.DataSource, Bazaar.Server.Tests.Souls.SoulDb.Shared).ListOpenAsync(me, 1, Ct);

        Assert.Equal("working", Assert.Single(cards).Title);
    }
}

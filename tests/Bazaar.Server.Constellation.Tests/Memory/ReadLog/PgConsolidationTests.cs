using Bazaar.Server.Constellation.Memory;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Constellation.Tests.Memory.ReadLog;

/// <summary>The consolidation lock and consumed marker on real PostgreSQL (docs/design/08-memory-system.md section 7.1).</summary>
public sealed class PgConsolidationTests(ReadLogDb db) : IClassFixture<ReadLogDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static string Agent() => "agent-" + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task The_cursor_starts_empty_moves_forward_and_never_back()
    {
        SkipWithoutDatabase();
        var cursor = new PgConsolidationCursor(db.DataSource);
        var agent = Agent();

        Assert.Null(await cursor.GetAsync(agent, Ct));
        await cursor.AdvanceAsync(agent, "01JAAAAAAAAAAAAAAAAAAAAAA2", Ct);
        await cursor.AdvanceAsync(agent, "01JAAAAAAAAAAAAAAAAAAAAAA1", Ct);
        Assert.Equal("01JAAAAAAAAAAAAAAAAAAAAAA2", await cursor.GetAsync(agent, Ct));

        await cursor.AdvanceAsync(agent, "01JAAAAAAAAAAAAAAAAAAAAAA3", Ct);
        Assert.Equal("01JAAAAAAAAAAAAAAAAAAAAAA3", await cursor.GetAsync(agent, Ct));
    }

    [Fact]
    public async Task Cursors_are_per_agent()
    {
        SkipWithoutDatabase();
        var cursor = new PgConsolidationCursor(db.DataSource);
        var (a, b) = (Agent(), Agent());

        await cursor.AdvanceAsync(a, "01JAAAAAAAAAAAAAAAAAAAAAA9", Ct);

        Assert.Null(await cursor.GetAsync(b, Ct));
    }

    [Fact]
    public async Task One_run_per_agent_a_second_is_refused_until_the_first_is_released()
    {
        SkipWithoutDatabase();
        var locks = new PgConsolidationLock(db.DataSource);
        var agent = Agent();

        var first = await locks.TryAcquireAsync(agent, Ct);
        Assert.NotNull(first);
        Assert.Null(await locks.TryAcquireAsync(agent, Ct));

        // Another agent is not blocked.
        using (var other = await locks.TryAcquireAsync(Agent(), Ct))
        {
            Assert.NotNull(other);
        }

        first.Dispose();
        using var again = await locks.TryAcquireAsync(agent, Ct);
        Assert.NotNull(again);
    }

    [Fact]
    public async Task A_lease_disposed_twice_is_harmless()
    {
        SkipWithoutDatabase();
        var locks = new PgConsolidationLock(db.DataSource);
        var agent = Agent();

        var lease = await locks.TryAcquireAsync(agent, Ct);
        lease!.Dispose();
        lease.Dispose();

        using var again = await locks.TryAcquireAsync(agent, Ct);
        Assert.NotNull(again);
    }
}

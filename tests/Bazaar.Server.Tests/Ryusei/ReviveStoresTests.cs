using Bazaar.RyuseiFuda;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Server.Tests.Kanban.Data;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Tests.Ryusei;

/// <summary>The revive resume ledger and the Dispatch offer exclusions (migration ryusei/0005, doc 12 "Resume of stalled In progress cards") on real PostgreSQL.</summary>
public sealed class ReviveStoresTests(KanbanDb db) : IClassFixture<KanbanDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    [Fact]
    public async Task The_ledger_keeps_rows_across_store_instances_and_refuses_a_taken_number()
    {
        SkipWithoutDatabase();
        var task = Guid.CreateVersion7();
        var agent = Guid.CreateVersion7();
        var at = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

        var first = new PgReviveLedger(db.DataSource);
        Assert.True(await first.TryAddAsync(new ReviveRecord(task, 1, agent, 3, at), Ct));
        Assert.True(await first.TryAddAsync(new ReviveRecord(task, 2, agent, 3, at.AddMinutes(20)), Ct));
        Assert.False(await first.TryAddAsync(new ReviveRecord(task, 2, Guid.CreateVersion7(), 9, at.AddHours(1)), Ct));

        // A second instance (a restarted host) reads the same rows.
        var second = new PgReviveLedger(db.DataSource);
        var rows = await second.ListForTasksAsync([task, Guid.CreateVersion7()], Ct);
        Assert.Equal([1, 2], rows.Select(r => r.N));
        Assert.All(rows, r => Assert.Equal((agent, 3L), (r.AgentId, r.CardVersion)));
        Assert.Equal(at.AddMinutes(20), rows[1].At);
        Assert.Contains(await second.ListSinceAsync(at.AddMinutes(10), Ct), r => r.TaskId == task && r.N == 2);
        Assert.DoesNotContain(await second.ListSinceAsync(at.AddMinutes(10), Ct), r => r.TaskId == task && r.N == 1);
        Assert.Empty(await second.ListForTasksAsync([], Ct));
    }

    [Fact]
    public async Task Exclusions_expire_and_a_later_exclusion_replaces_an_earlier_one()
    {
        SkipWithoutDatabase();
        var task = Guid.CreateVersion7();
        var agent = Guid.CreateVersion7();
        var now = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

        var store = new PgCardOfferExclusions(db.DataSource);
        await store.ExcludeAsync(task, agent, now.AddHours(1), Ct);
        Assert.Contains((task, agent), await new PgCardOfferExclusions(db.DataSource).ListActiveAsync(now, Ct));
        Assert.DoesNotContain((task, agent), await store.ListActiveAsync(now.AddHours(2), Ct));

        await store.ExcludeAsync(task, agent, now.AddHours(5), Ct);
        Assert.Contains((task, agent), await store.ListActiveAsync(now.AddHours(2), Ct));
        Assert.DoesNotContain((task, Guid.CreateVersion7()), await store.ListActiveAsync(now, Ct));
    }
}

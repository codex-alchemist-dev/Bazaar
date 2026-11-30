using System.Collections.Immutable;
using Bazaar.Server.Security.Readers;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.ReaderSessions.Postgres.Tests;

public sealed class PostgresReaderSessionsTests
{
    private static readonly Guid _ref = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static HandoverRecord Row(HandoverStatus status = HandoverStatus.Accepted, string agent = "agent-1")
    {
        var id = Guid.NewGuid();
        return new HandoverRecord(
            id, Guid.NewGuid(), agent, "mail_triage", status,
            status == HandoverStatus.Accepted ? """{"a":"b"}""" : "{}", [_ref],
            status == HandoverStatus.Accepted ? null : new QuarantineRecord(id, HandoverRejectCode.WrongType, "detail"),
            new DateTimeOffset(2026, 11, 30, 1, 2, 3, TimeSpan.Zero));
    }

    [Fact]
    public void The_di_extension_registers_both_stores_and_keeps_a_callers_own()
    {
        var own = new InMemoryReaderScratchStore();
        var services = new ServiceCollection();
        services.AddSingleton<IReaderScratchStore>(own);
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost"));
        services.AddBazaarReaderSessionsPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.Same(own, provider.GetRequiredService<IReaderScratchStore>());
        Assert.IsType<PostgresHandoverStore>(provider.GetRequiredService<IHandoverStore>());
    }

    [Fact]
    public async Task A_saved_row_round_trips_with_lineage()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, ReaderSessionsDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReaderSessionsDatabase.CreateAsync(ct);
        var store = new PostgresHandoverStore(db.DataSource);
        var row = Row();

        await store.SaveAsync(row, ct);
        var read = await store.GetAsync(row.HandoverId, ct);

        Assert.NotNull(read);
        Assert.Equal(row.ReaderAgentId, read.ReaderAgentId);
        Assert.Equal(HandoverStatus.Accepted, read.Status);
        Assert.Equal(ImmutableArray.Create(_ref), read.SourceRefs);
        Assert.Contains("\"a\"", read.PayloadJson);
        Assert.Null(read.Quarantine);
        Assert.Null(await store.GetAsync(Guid.NewGuid(), ct));
        await Assert.ThrowsAsync<PostgresException>(() => store.SaveAsync(row, ct));
    }

    [Fact]
    public async Task A_quarantined_row_keeps_its_reason_and_an_empty_payload()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, ReaderSessionsDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReaderSessionsDatabase.CreateAsync(ct);
        var store = new PostgresHandoverStore(db.DataSource);
        var row = Row(HandoverStatus.Quarantined);

        await store.SaveAsync(row, ct);
        var read = await store.GetAsync(row.HandoverId, ct);

        Assert.Equal("{}", read!.PayloadJson);
        Assert.Equal(HandoverRejectCode.WrongType, read.Quarantine!.Code);
        Assert.Equal("detail", read.Quarantine.Detail);
    }

    [Fact]
    public async Task Only_a_quarantined_row_can_be_released()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, ReaderSessionsDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReaderSessionsDatabase.CreateAsync(ct);
        var store = new PostgresHandoverStore(db.DataSource);
        var quarantined = Row(HandoverStatus.Quarantined);
        var accepted = Row();
        await store.SaveAsync(quarantined, ct);
        await store.SaveAsync(accepted, ct);
        var owner = new OwnerPrincipal("owner-1");

        Assert.True(await store.ReleaseAsync(quarantined.HandoverId, owner, ct));
        Assert.False(await store.ReleaseAsync(quarantined.HandoverId, owner, ct));
        Assert.False(await store.ReleaseAsync(accepted.HandoverId, owner, ct));

        var released = (await store.GetAsync(quarantined.HandoverId, ct))!;
        Assert.Equal(HandoverStatus.Released, released.Status);
        Assert.Equal(HandoverRejectCode.WrongType, released.Quarantine!.Code);
        Assert.Equal(HandoverStatus.Accepted, (await store.GetAsync(accepted.HandoverId, ct))!.Status);
    }

    [Fact]
    public async Task Undelivered_listing_skips_delivered_quarantined_and_other_agents_rows_and_keeps_the_first_delivery_time()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, ReaderSessionsDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReaderSessionsDatabase.CreateAsync(ct);
        var store = new PostgresHandoverStore(db.DataSource);
        var pending = Row();
        var delivered = Row();
        await store.SaveAsync(pending, ct);
        await store.SaveAsync(delivered, ct);
        await store.SaveAsync(Row(HandoverStatus.Quarantined), ct);
        await store.SaveAsync(Row(agent: "agent-2"), ct);
        var first = new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero);
        await store.MarkDeliveredAsync(delivered.HandoverId, first, ct);
        await store.MarkDeliveredAsync(delivered.HandoverId, first.AddHours(1), ct);

        var list = await store.ListUndeliveredAsync("agent-1", 10, ct);

        Assert.Equal(pending.HandoverId, Assert.Single(list).HandoverId);
        Assert.Equal(first, (await store.GetAsync(delivered.HandoverId, ct))!.DeliveredAt);
    }

    [Fact]
    public async Task Scratch_is_per_session_purged_completely_and_refuses_later_writes()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, ReaderSessionsDatabase.Skip);
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReaderSessionsDatabase.CreateAsync(ct);
        var scratch = new PostgresReaderScratchStore(db.DataSource);
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();

        await scratch.PutAsync(one, "input", "text one", ct);
        await scratch.PutAsync(one, "input", "replaced", ct);
        await scratch.PutAsync(two, "input", "text two", ct);
        Assert.Equal("replaced", await scratch.GetAsync(one, "input", ct));

        await scratch.PurgeAsync(one, ct);
        await scratch.PurgeAsync(one, ct);

        Assert.Null(await scratch.GetAsync(one, "input", ct));
        Assert.Equal("text two", await scratch.GetAsync(two, "input", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scratch.PutAsync(one, "input", "late", ct));
    }
}

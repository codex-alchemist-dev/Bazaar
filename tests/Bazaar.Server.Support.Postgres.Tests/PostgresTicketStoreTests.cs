using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Support.Abstractions;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Cdax.Database;
using Npgsql;

namespace Bazaar.Server.Support.Postgres.Tests;

/// <summary>
/// The ticket store against PostgreSQL, over the base module's own migration (namespace <c>support</c>). The server comes from
/// <c>BAZAAR_TEST_PG</c>, or a Testcontainers container when it is unset (<see cref="PgSource"/>); these tests need Docker or that variable.
/// </summary>
public sealed class PostgresTicketStoreTests
{
    private static readonly Principal _alice = Principal.User("alice");
    private static readonly Principal _bob = Principal.User("bob");
    private static readonly DateTimeOffset _t0 = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero).AddTicks(7);

    private static async Task<PgTestDatabase> OpenAsync(CancellationToken ct)
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        return await PgTestDatabase.CreateAsync("support", MigrateAsync, ct);
    }

    private static async Task MigrateAsync(NpgsqlDataSource dataSource, CancellationToken ct) =>
        await new MigrationRunner(dataSource).MigrateAsync(
            new ComponentSql(typeof(SupportComponent).Assembly), MigrateCommand.CurrentProvider(), ct);

    private static Ticket NewTicket(Principal by, int minute = 0, TicketCategory category = TicketCategory.Problem) =>
        new(TicketId.New(), by, category, "Cannot sign in", TicketStatus.Open, null, _t0.AddMinutes(minute), _t0.AddMinutes(minute), by.Kind == PrincipalKind.Agent);

    private static TicketMessage First(Ticket t) => new(t.Id, 0, t.CreatedBy, MessageVisibility.Public, "It fails.", 0, t.CreatedAt);

    private static async Task<Ticket> CreateAsync(PostgresTicketStore store, Ticket t, CancellationToken ct, params TicketLink[] links)
    {
        Assert.True(await store.TryCreateAsync(t, First(t), links, ct));
        return t;
    }

    [Fact]
    public async Task Create_stores_the_ticket_its_first_message_and_links_and_a_taken_id_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var t = NewTicket(_alice);
        var link = new TicketLink(t.Id, TicketLinkKind.Gc, "gc-1", _alice, _t0);

        await CreateAsync(store, t, ct, link, link with { AddedBy = _bob });

        Assert.False(await store.TryCreateAsync(t, First(t), [], ct));
        var read = await store.GetAsync(t.Id, ct);
        Assert.NotNull(read);
        Assert.Equal(t.Id, read.Id);
        Assert.Equal(_alice, read.CreatedBy);
        Assert.Equal(TicketStatus.Open, read.Status);
        Assert.False(read.AgentOrigin);
        var message = Assert.Single(await store.ListMessagesAsync(t.Id, ct));
        Assert.Equal((1L, 1), (message.Seq, message.Revision));
        Assert.Equal(_alice, Assert.Single(await store.ListLinksAsync(t.Id, ct)).AddedBy);
        Assert.Null(await store.GetAsync(TicketId.New(), ct));
    }

    [Fact]
    public async Task Timestamps_survive_the_round_trip_to_the_microsecond_so_a_compare_and_set_can_match()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var created = await CreateAsync(store, NewTicket(_alice), ct);

        var next = created with { Status = TicketStatus.InProgress, UpdatedAt = _t0.AddMinutes(1) };

        Assert.True(await store.TryReplaceAsync(created, next, ct));
        var read = await store.GetAsync(created.Id, ct);
        Assert.Equal(TicketStatus.InProgress, read!.Status);
        Assert.Equal(_t0.AddMinutes(1).UtcDateTime.Ticks / 10, read.UpdatedAt.UtcDateTime.Ticks / 10);
    }

    [Fact]
    public async Task Replace_is_a_compare_and_set_and_a_stale_expectation_changes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var created = await CreateAsync(store, NewTicket(_alice), ct);
        var mine = created with { Status = TicketStatus.InProgress, AssignedTo = _bob, UpdatedAt = _t0.AddMinutes(1) };
        var theirs = created with { Status = TicketStatus.Closed, UpdatedAt = _t0.AddMinutes(2) };

        Assert.True(await store.TryReplaceAsync(created, mine, ct));
        Assert.False(await store.TryReplaceAsync(created, theirs, ct));
        Assert.False(await store.TryReplaceAsync(created, created with { Id = TicketId.New() }, ct));

        var read = await store.GetAsync(created.Id, ct);
        Assert.Equal(TicketStatus.InProgress, read!.Status);
        Assert.Equal(_bob, read.AssignedTo);
        Assert.True(await store.TryReplaceAsync(mine, mine with { AssignedTo = null, Status = TicketStatus.Resolved, ResolvedAt = _t0.AddMinutes(3), UpdatedAt = _t0.AddMinutes(3) }, ct));
        Assert.NotNull((await store.GetAsync(created.Id, ct))!.ResolvedAt);
    }

    [Fact]
    public async Task List_filters_orders_by_last_activity_and_pages_with_a_total()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var a = await CreateAsync(store, NewTicket(_alice, 1), ct);
        var b = await CreateAsync(store, NewTicket(_bob, 2), ct);
        var c = await CreateAsync(store, NewTicket(_alice, 3), ct);
        Assert.True(await store.TryReplaceAsync(b, b with { Status = TicketStatus.InProgress, AssignedTo = _alice, UpdatedAt = _t0.AddMinutes(9) }, ct));

        var all = await store.ListAsync(new TicketFilter(), ct);
        var mine = await store.ListAsync(new TicketFilter(CreatedBy: _alice), ct);
        var unassigned = await store.ListAsync(new TicketFilter(UnassignedOnly: true), ct);
        var assigned = await store.ListAsync(new TicketFilter(AssignedTo: _alice), ct);
        var working = await store.ListAsync(new TicketFilter(Statuses: [TicketStatus.InProgress]), ct);
        var paged = await store.ListAsync(new TicketFilter(Offset: 1, Limit: 1), ct);
        var late = await store.ListAsync(new TicketFilter(CreatedAfter: _t0.AddMinutes(1)), ct);

        Assert.Equal([b.Id, c.Id, a.Id], all.Items.Select(t => t.Id));
        Assert.Equal(3, all.Total);
        Assert.Equal([c.Id, a.Id], mine.Items.Select(t => t.Id));
        Assert.Equal(2, unassigned.Total);
        Assert.Equal([b.Id], assigned.Items.Select(t => t.Id));
        Assert.Equal([b.Id], working.Items.Select(t => t.Id));
        Assert.Equal([c.Id], paged.Items.Select(t => t.Id));
        Assert.Equal(3, paged.Total);
        Assert.Equal(2, late.Total);
        Assert.Empty((await store.ListAsync(new TicketFilter(UpdatedAtOrBefore: _t0), ct)).Items);
    }

    [Fact]
    public async Task Messages_take_the_next_seq_edits_take_the_next_revision_and_nothing_is_overwritten()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var t = await CreateAsync(store, NewTicket(_alice), ct);

        var second = await store.AppendMessageAsync(new TicketMessage(t.Id, 0, _bob, MessageVisibility.Internal, "note", 0, _t0.AddMinutes(1)), ct);
        var edit = await store.AppendMessageAsync(new TicketMessage(t.Id, 1, _alice, MessageVisibility.Public, "It fails (edited).", 0, _t0.AddMinutes(2)), ct);

        Assert.Equal((2L, 1, MessageVisibility.Internal), (second!.Seq, second.Revision, second.Visibility));
        Assert.Equal((1L, 2), (edit!.Seq, edit.Revision));
        Assert.True(edit.Edited);
        var all = await store.ListMessagesAsync(t.Id, ct);
        Assert.Equal([(1L, 1), (1L, 2), (2L, 1)], all.Select(m => (m.Seq, m.Revision)));
        Assert.Equal("It fails.", all[0].Body);
    }

    [Fact]
    public async Task Message_for_a_missing_ticket_or_a_missing_message_is_refused_with_null()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var t = await CreateAsync(store, NewTicket(_alice), ct);

        Assert.Null(await store.AppendMessageAsync(new TicketMessage(TicketId.New(), 0, _bob, MessageVisibility.Public, "x", 0, _t0), ct));
        Assert.Null(await store.AppendMessageAsync(new TicketMessage(t.Id, 9, _bob, MessageVisibility.Public, "x", 0, _t0), ct));
        Assert.Single(await store.ListMessagesAsync(t.Id, ct));
    }

    [Fact]
    public async Task Concurrent_messages_get_distinct_sequence_numbers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var t = await CreateAsync(store, NewTicket(_alice), ct);

        var stored = await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            store.AppendMessageAsync(new TicketMessage(t.Id, 0, _bob, MessageVisibility.Public, "m" + i, 0, _t0), ct).AsTask()));

        Assert.Equal(8, stored.Select(m => m!.Seq).Distinct().Count());
        Assert.Equal(9, (await store.ListMessagesAsync(t.Id, ct)).Count);
    }

    [Fact]
    public async Task Link_is_added_once_and_a_link_to_a_missing_ticket_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var t = await CreateAsync(store, NewTicket(_alice), ct);
        var link = new TicketLink(t.Id, TicketLinkKind.PullRequest, "42", _bob, _t0);

        Assert.True(await store.AddLinkAsync(link, ct));
        Assert.False(await store.AddLinkAsync(link, ct));
        Assert.False(await store.AddLinkAsync(link with { Ticket = TicketId.New() }, ct));
        Assert.Single(await store.ListLinksAsync(t.Id, ct));
    }

    [Fact]
    public async Task Events_get_increasing_sequence_numbers_and_the_oldest_unassigned_open_ticket_is_reported()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        Assert.Null(await store.OldestUnassignedOpenAsync(ct));
        var older = await CreateAsync(store, NewTicket(_alice, 1), ct);
        var newer = await CreateAsync(store, NewTicket(_alice, 5), ct);

        var s1 = await store.AppendEventAsync(new SupportEvent(SupportEventKind.Opened, older.Id, "s", TicketStatus.Open, _alice, _t0), ct);
        var s2 = await store.AppendEventAsync(new SupportEvent(SupportEventKind.Message, older.Id, "s", TicketStatus.Open, _bob, _t0), ct);

        Assert.True(s2 > s1);
        Assert.Equal(_t0.AddMinutes(1).UtcDateTime.Ticks / 10, (await store.OldestUnassignedOpenAsync(ct))!.Value.UtcDateTime.Ticks / 10);
        Assert.True(await store.TryReplaceAsync(older, older with { AssignedTo = _bob }, ct));
        Assert.Equal(newer.CreatedAt.UtcDateTime.Ticks / 10, (await store.OldestUnassignedOpenAsync(ct))!.Value.UtcDateTime.Ticks / 10);
    }

    [Fact]
    public async Task Agent_ticket_keeps_its_origin_and_the_schema_refuses_a_mismatched_origin()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);
        var store = new PostgresTicketStore(db.DataSource);
        var agent = Principal.Agent("charles");
        var t = await CreateAsync(store, NewTicket(agent, 0, TicketCategory.PlatformProblem), ct);

        Assert.True((await store.GetAsync(t.Id, ct))!.AgentOrigin);
        var wrong = NewTicket(_alice) with { AgentOrigin = true };
        await Assert.ThrowsAsync<PostgresException>(async () => await store.TryCreateAsync(wrong, First(wrong), [], ct));
    }

    [Fact]
    public async Task Migration_reruns_as_a_no_op()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await OpenAsync(ct);

        await MigrateAsync(db.DataSource, ct);

        await using var count = db.DataSource.CreateCommand("SELECT count(*) FROM schema_migrations WHERE namespace = 'support' AND version = 1");
        Assert.Equal(1L, await count.ExecuteScalarAsync(ct));
    }
}

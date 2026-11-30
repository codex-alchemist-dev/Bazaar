using Bazaar.Server.Data.Migrations;
using Bazaar.Server.IssueFiler.Postgres;
using Bazaar.Testing.Postgres;
using Cdax.Core;
using Cdax.Database;

namespace Bazaar.Server.IssueFiler.Postgres.Tests;

public sealed class StateTests : IAsyncLifetime
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    private static readonly Principal _owner = Principal.User("dom");
    private PgTestDatabase? _db;
    private PostgresIssueState _state = null!;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        _db = await PgTestDatabase.CreateAsync(
            "issuestate",
            async (ds, token) => await new MigrationRunner(ds).MigrateAsync(
                new EmbeddedMigrationSource(typeof(PostgresIssueState).Assembly), MigrateCommand.CurrentProvider(), token).ConfigureAwait(false),
            TestContext.Current.CancellationToken);
        _state = new PostgresIssueState(_db.DataSource);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null)
        {
            await _db.DisposeAsync();
        }
    }

    private static IssueSignal Signal(string fp, DateTimeOffset at, string? version = "0.1.0") =>
        new("kodo.incident", "issue-filer-source-kodo", fp, new SignalScope("install", "main"), Severity.Error, "s", new Dictionary<string, string>(), version, at);

    [Fact]
    public async Task Occurrences_create_then_count_a_group_and_keep_first_and_last_seen()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await _state.RecordOccurrenceAsync(Signal("fp1", _t0, "0.1.0"), ct);
        var second = await _state.RecordOccurrenceAsync(Signal("fp1", _t0.AddHours(2), "0.2.0"), ct);
        var older = await _state.RecordOccurrenceAsync(Signal("fp1", _t0.AddHours(-1), null), ct);

        Assert.Equal(1, first.OccurrenceCount);
        Assert.Equal(2, second.OccurrenceCount);
        Assert.Equal(3, older.OccurrenceCount);
        Assert.Equal(_t0.AddHours(-1), older.FirstSeenAt);
        Assert.Equal(_t0.AddHours(2), older.LastSeenAt);
        Assert.Equal("0.1.0", older.FirstSeenVersion);
        Assert.Equal("0.2.0", older.LastSeenVersion);
        Assert.Equal(IssueGroupStatus.Open, older.Status);
    }

    [Fact]
    public async Task Deferred_groups_list_oldest_first_and_comment_date_is_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        await _state.RecordOccurrenceAsync(Signal("late", _t0.AddHours(1)), ct);
        await _state.RecordOccurrenceAsync(Signal("early", _t0), ct);
        await _state.SetStatusAsync("late", IssueGroupStatus.FilingDeferred, ct);
        await _state.SetStatusAsync("early", IssueGroupStatus.FilingDeferred, ct);
        await _state.MarkCommentedAsync("early", new DateOnly(2026, 11, 30), ct);

        var deferred = await _state.ListDeferredAsync(10, ct);

        Assert.Equal(["early", "late"], deferred.Select(g => g.Fingerprint));
        Assert.Equal(new DateOnly(2026, 11, 30), (await _state.GetAsync("early", ct))!.LastCommentDate);
    }

    [Fact]
    public async Task References_round_trip_and_only_open_stale_ones_are_due_for_sync()
    {
        var ct = TestContext.Current.CancellationToken;
        await _state.UpsertAsync(new IssueRef("a", "gh", "o/r", "1", "https://x/1", false, null, _t0), ct);
        await _state.UpsertAsync(new IssueRef("b", "gh", "o/r", "2", null, false, null, _t0.AddHours(5)), ct);
        await _state.UpsertAsync(new IssueRef("c", "gh", "o/r", "3", null, true, "0.2.0", _t0), ct);

        var due = await _state.ListDueForSyncAsync(_t0.AddHours(1), 10, ct);
        await _state.UpdateStateAsync("a", "gh", "o/r", true, "0.3.0", _t0.AddHours(2), ct);
        var updated = await _state.GetAsync("a", "gh", "o/r", ct);

        Assert.Equal(["a"], due.Select(r => r.Fingerprint));
        Assert.True(updated!.Closed);
        Assert.Equal("0.3.0", updated.FixedInVersion);
        Assert.Null(await _state.GetAsync("zzz", "gh", "o/r", ct));
    }

    [Fact]
    public async Task A_hold_is_decided_once_and_its_body_is_deleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        await _state.CreateAsync(new IssueHold(id, "fp", HoldReasons.ConsentAsk, "title", "body", _t0, _t0.AddDays(7), null, null), ct);

        Assert.Single(await _state.ListPendingAsync(_t0.AddHours(1), 10, ct));
        Assert.True(await _state.DecideAsync(id, _owner, HoldDecision.Approved, ct));
        Assert.False(await _state.DecideAsync(id, _owner, HoldDecision.Rejected, ct));

        var hold = (await _state.GetAsync(id, ct))!;
        Assert.Equal(HoldDecision.Approved, hold.Decision);
        Assert.Equal(_owner, hold.DecidedBy);
        Assert.Equal(string.Empty, hold.RenderedBody);
        Assert.Empty(await _state.ListPendingAsync(_t0.AddHours(1), 10, ct));
    }

    [Fact]
    public async Task Expiry_marks_only_overdue_undecided_holds_and_clears_their_bodies()
    {
        var ct = TestContext.Current.CancellationToken;
        var overdue = Guid.NewGuid();
        var live = Guid.NewGuid();
        await _state.CreateAsync(new IssueHold(overdue, "a", HoldReasons.NoSink, "t", "b", _t0, _t0.AddDays(1), null, null), ct);
        await _state.CreateAsync(new IssueHold(live, "b", HoldReasons.RateCap, "t", "b", _t0, _t0.AddDays(9), null, null), ct);

        var expired = await _state.ExpireAsync(_t0.AddDays(2), ct);

        Assert.Equal(1, expired);
        Assert.Equal(HoldDecision.Expired, (await _state.GetAsync(overdue, ct))!.Decision);
        Assert.Equal(string.Empty, (await _state.GetAsync(overdue, ct))!.RenderedBody);
        Assert.Equal("b", (await _state.GetAsync(live, ct))!.RenderedBody);
        await Assert.ThrowsAsync<ArgumentException>(async () => await _state.DecideAsync(live, _owner, HoldDecision.Expired, ct));
    }

    [Fact]
    public async Task Consent_has_no_row_until_set_and_a_later_set_replaces_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var scope = new SignalScope("user", "dom");
        Assert.Null(await _state.GetAsync(scope, "crash", "gh", ct));

        await _state.SetAsync(new IssueConsent(scope, "crash", "gh", ConsentMode.Ask, _owner, _t0), ct);
        await _state.SetAsync(new IssueConsent(scope, "crash", "gh", ConsentMode.Off, _owner, _t0.AddHours(1)), ct);

        var row = (await _state.GetAsync(scope, "crash", "gh", ct))!;
        Assert.Equal(ConsentMode.Off, row.Mode);
        Assert.Equal(_t0.AddHours(1), row.SetAt);
        Assert.Single(await _state.ListAsync(ct));
    }

    [Fact]
    public async Task The_rate_window_never_exceeds_its_limit_even_under_concurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => _state.TryTakeAsync("day:all", _t0, 5, ct).AsTask()));

        Assert.Equal(5, results.Count(r => r));
        Assert.Equal(5, await _state.CountAsync("day:all", _t0, ct));
        Assert.False(await _state.TryTakeAsync("day:all", _t0, 0, ct));
        Assert.True(await _state.TryTakeAsync("day:all", _t0.AddDays(1), 5, ct));
        Assert.Equal(1, await _state.PruneAsync(_t0.AddHours(12), ct));
    }
}

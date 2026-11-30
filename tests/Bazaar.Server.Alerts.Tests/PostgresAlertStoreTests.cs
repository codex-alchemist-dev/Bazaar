using Bazaar.Server.Alerts.Postgres;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Alerts.Tests;

public sealed class PostgresAlertStoreTests(AlertDb db) : IClassFixture<AlertDb>
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SkipWithoutDatabase() =>
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

    private static AlertRecord Alert(string fp, string tier = "yellow", AlertState state = AlertState.Open) =>
        new(Guid.NewGuid(), "council", "council.escalation", fp, tier, state, "vote:1", new Dictionary<string, string> { ["vote"] = "1" },
            AlertSourceTrust.Clean, "owner", null, _t0, null, null, null, null, null, _t0.AddHours(4), 0, _t0);

    private static AlertEvent Ev(AlertRecord a, string kind = "opened") => new(a.AlertId, kind, AlertActorKind.System, "council", _t0, "tier=yellow");

    private PostgresAlertStore Store() => new(db.DataSource);

    [Fact]
    public async Task Save_then_get_round_trips_every_field()
    {
        SkipWithoutDatabase();
        var a = Alert("rt-1") with { SubjectOwnerId = "charles", ExpiresAt = _t0.AddDays(1), AckBy = "dom", AckAt = _t0.AddMinutes(3), SourceTrust = AlertSourceTrust.Soft, ReminderCount = 2 };
        await Store().SaveAsync(a, Ev(a), Ct);
        var back = await Store().GetAsync(a.AlertId, Ct);
        Assert.NotNull(back);
        Assert.Equal(a.AlertId, back.AlertId);
        Assert.Equal("charles", back.SubjectOwnerId);
        Assert.Equal(AlertSourceTrust.Soft, back.SourceTrust);
        Assert.Equal(2, back.ReminderCount);
        Assert.Equal(a.ExpiresAt, back.ExpiresAt);
        Assert.Equal("1", back.PayloadIds["vote"]);
        Assert.Equal(a.NextReminderAt, back.NextReminderAt);
    }

    [Fact]
    public async Task Find_open_by_fingerprint_ignores_closed_alerts()
    {
        SkipWithoutDatabase();
        var closed = Alert("fp-closed", state: AlertState.Resolved) with { ResolvedAt = _t0 };
        await Store().SaveAsync(closed, Ev(closed, "resolved"), Ct);
        Assert.Null(await Store().FindOpenByFingerprintAsync("fp-closed", Ct));
        var open = Alert("fp-closed");
        await Store().SaveAsync(open, Ev(open), Ct);
        Assert.Equal(open.AlertId, (await Store().FindOpenByFingerprintAsync("fp-closed", Ct))!.AlertId);
    }

    [Fact]
    public async Task A_second_live_alert_with_the_same_fingerprint_is_a_conflict()
    {
        SkipWithoutDatabase();
        var a = Alert("fp-dup");
        await Store().SaveAsync(a, Ev(a), Ct);
        var b = Alert("fp-dup");
        await Assert.ThrowsAsync<AlertConflictException>(async () => await Store().SaveAsync(b, Ev(b), Ct));
        Assert.Null(await Store().GetAsync(b.AlertId, Ct));
    }

    [Fact]
    public async Task Updating_an_alert_appends_events_in_order()
    {
        SkipWithoutDatabase();
        var a = Alert("fp-ev");
        await Store().SaveAsync(a, Ev(a), Ct);
        await Store().SaveAsync(a with { State = AlertState.Acknowledged, AckBy = "dom", AckAt = _t0.AddMinutes(1) }, new AlertEvent(a.AlertId, "acknowledged", AlertActorKind.Owner, "dom", _t0.AddMinutes(1), null), Ct);
        var events = await Store().ListEventsAsync(a.AlertId, Ct);
        Assert.Equal(["opened", "acknowledged"], events.Select(e => e.Kind));
        Assert.Equal(AlertActorKind.Owner, events[1].ActorKind);
        Assert.Equal(AlertState.Acknowledged, (await Store().GetAsync(a.AlertId, Ct))!.State);
    }

    [Fact]
    public async Task Events_are_append_only()
    {
        SkipWithoutDatabase();
        var a = Alert("fp-ao");
        await Store().SaveAsync(a, Ev(a), Ct);
        await using var cmd = db.DataSource.CreateCommand("UPDATE alert_event SET detail = 'tampered' WHERE alert_id = @id");
        cmd.Parameters.AddWithValue("id", a.AlertId);
        await Assert.ThrowsAsync<PostgresException>(async () => await cmd.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    public async Task List_live_skips_closed_alerts_and_respects_the_limit()
    {
        SkipWithoutDatabase();
        var live = Alert("ll-live");
        var done = Alert("ll-done", state: AlertState.Expired);
        await Store().SaveAsync(live, Ev(live), Ct);
        await Store().SaveAsync(done, Ev(done, "expired"), Ct);
        var all = await Store().ListLiveAsync(1000, Ct);
        Assert.Contains(all, x => x.AlertId == live.AlertId);
        Assert.DoesNotContain(all, x => x.AlertId == done.AlertId);
        Assert.Single(await Store().ListLiveAsync(1, Ct));
    }

    [Fact]
    public async Task The_service_publishes_acknowledges_and_resolves_over_postgres()
    {
        SkipWithoutDatabase();
        var tiers = AlertTierRegistry.Default;
        var life = new AlertLifecycle(tiers, k => AlertDefaultPolicies.For(k, tiers), TimeSpan.FromHours(24));
        var clock = new TestClock(_t0);
        var svc = new AlertService(life, Store(), [], clock);
        var pub = new AlertPublication("kodo", "kodo.health", "e2e-1", "red", "incident:7", new Dictionary<string, string> { ["incident"] = "7" });
        var r = await svc.PublishAsync(pub, Ct);
        Assert.True(r!.Created);
        Assert.False((await svc.PublishAsync(pub, Ct))!.Created);
        await ((IAlertActions)svc).AcknowledgeAsync(r.Alert.AlertId, AlertActor.Owner("dom"), Ct);
        await svc.ResolveAsync("e2e-1", "kodo", Ct);
        Assert.Equal(AlertState.Resolved, (await Store().GetAsync(r.Alert.AlertId, Ct))!.State);
        Assert.Equal(["opened", "refreshed", "acknowledged", "resolved"], (await Store().ListEventsAsync(r.Alert.AlertId, Ct)).Select(e => e.Kind));
    }
}

using Bazaar.Server.Alerts;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertServiceTests
{
    private static readonly AlertTierRegistry _tiers = AlertTierRegistry.Default;
    private readonly FakeAlertStore _store = new();
    private readonly RecordingSubscriber _sub = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero));

    private static AlertLifecycle Life() => new(_tiers, k => AlertDefaultPolicies.For(k, _tiers), TimeSpan.FromHours(24));

    private AlertService Service(int cap = 60) => new(Life(), _store, [_sub], _clock, null, cap);

    private static AlertPublication Pub(string tier = "yellow", string fp = "council:1", string producer = "council") =>
        new(producer, "council.escalation", fp, tier, "vote:1", new Dictionary<string, string> { ["vote"] = "1" });

    [Fact]
    public async Task Publish_stores_the_alert_and_notifies_subscribers()
    {
        var r = await Service().PublishAsync(Pub(), TestContext.Current.CancellationToken);
        Assert.True(r!.Created);
        Assert.Single(_store.Alerts);
        var seen = Assert.Single(_sub.Seen);
        Assert.Equal("opened", seen.Change.Kind);
    }

    [Fact]
    public async Task A_repeat_of_the_same_fingerprint_folds_and_stays_quiet()
    {
        var s = Service();
        await s.PublishAsync(Pub(), TestContext.Current.CancellationToken);
        var again = await s.PublishAsync(Pub(), TestContext.Current.CancellationToken);
        Assert.False(again!.Created);
        Assert.Single(_store.Alerts);
        Assert.Single(_sub.Seen);
    }

    [Fact]
    public async Task A_higher_tier_raises_and_notifies()
    {
        var s = Service();
        await s.PublishAsync(Pub("yellow"), TestContext.Current.CancellationToken);
        var r = await s.PublishAsync(Pub("red"), TestContext.Current.CancellationToken);
        Assert.True(r!.TierRaised);
        Assert.Equal("raised", _sub.Seen[^1].Change.Kind);
    }

    [Fact]
    public async Task A_failing_subscriber_does_not_fail_the_publish()
    {
        _sub.Throw = true;
        Assert.NotNull(await Service().PublishAsync(Pub(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_write_conflict_is_retried_once_and_folds_into_the_other_alert()
    {
        _store.ConflictsToThrow = 1;
        var r = await Service().PublishAsync(Pub(), TestContext.Current.CancellationToken);
        Assert.False(r!.Created);
    }

    [Fact]
    public async Task Producer_rate_cap_refuses_and_counts_the_overflow()
    {
        var s = Service(cap: 2);
        Assert.NotNull(await s.PublishAsync(Pub(fp: "a"), TestContext.Current.CancellationToken));
        Assert.NotNull(await s.PublishAsync(Pub(fp: "b"), TestContext.Current.CancellationToken));
        Assert.Null(await s.PublishAsync(Pub(fp: "c"), TestContext.Current.CancellationToken));
        Assert.Equal(1, s.OverflowCount);
        Assert.NotNull(await s.PublishAsync(Pub(fp: "d", producer: "other"), TestContext.Current.CancellationToken));
        _clock.Now = _clock.Now.AddMinutes(1);
        Assert.NotNull(await s.PublishAsync(Pub(fp: "e"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Producer_resolve_closes_only_its_own_alert()
    {
        var s = Service();
        await s.PublishAsync(Pub(), TestContext.Current.CancellationToken);
        await s.ResolveAsync("council:1", "someone-else", TestContext.Current.CancellationToken);
        Assert.Equal(AlertState.Open, _store.Alerts.Values.Single().State);
        await s.ResolveAsync("council:1", "council", TestContext.Current.CancellationToken);
        Assert.Equal(AlertState.Resolved, _store.Alerts.Values.Single().State);
        Assert.Equal("resolved", _sub.Seen[^1].Change.Kind);
    }

    [Fact]
    public async Task Owner_acknowledges_and_the_event_records_the_actor()
    {
        var s = Service();
        var id = (await s.PublishAsync(Pub("red"), TestContext.Current.CancellationToken))!.Alert.AlertId;
        var a = await ((IAlertActions)s).AcknowledgeAsync(id, AlertActor.Owner("dom"), TestContext.Current.CancellationToken);
        Assert.Equal(AlertState.Acknowledged, a.State);
        Assert.Equal("dom", _store.Events[^1].ActorId);
    }

    [Fact]
    public async Task An_agent_cannot_acknowledge_red_through_the_service()
    {
        var s = Service();
        var r = (await s.PublishAsync(Pub("red") with { SubjectOwnerId = "charles" }, TestContext.Current.CancellationToken))!;
        var agent = new AlertActor(AlertActorKind.Agent, "charles", new HashSet<string>());
        await Assert.ThrowsAsync<AlertRuleException>(async () => await ((IAlertActions)s).AcknowledgeAsync(r.Alert.AlertId, agent, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Acting_on_an_unknown_alert_is_refused() =>
        await Assert.ThrowsAsync<AlertRuleException>(async () => await ((IAlertActions)Service()).AcknowledgeAsync(Guid.NewGuid(), AlertActor.Owner("o"), TestContext.Current.CancellationToken));
    [Fact]
    public async Task A_repeat_that_changes_nothing_writes_nothing_and_a_changed_payload_does()
    {
        var s = Service();
        await s.PublishAsync(Pub(), TestContext.Current.CancellationToken);
        var events = _store.Events.Count;
        await s.PublishAsync(Pub(), TestContext.Current.CancellationToken);
        Assert.Equal(events, _store.Events.Count);
        await s.PublishAsync(Pub() with { PayloadIds = new Dictionary<string, string> { ["vote"] = "2" } }, TestContext.Current.CancellationToken);
        Assert.Equal(events + 1, _store.Events.Count);
        Assert.Equal("refreshed", _store.Events[^1].Kind);
    }
}

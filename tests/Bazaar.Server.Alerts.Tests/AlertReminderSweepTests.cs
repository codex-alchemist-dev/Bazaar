using Bazaar.Server.Alerts;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertReminderSweepTests
{
    private static readonly AlertTierRegistry _tiers = AlertTierRegistry.Default;
    private readonly FakeAlertStore _store = new();
    private readonly RecordingSubscriber _sub = new();
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero));

    private (AlertService Service, AlertReminderSweep Sweep) Build(Func<string, AlertTierPolicy>? policy = null, Func<DateTimeOffset, bool>? quiet = null)
    {
        var life = new AlertLifecycle(_tiers, policy ?? (k => AlertDefaultPolicies.For(k, _tiers)), TimeSpan.FromHours(24));
        var svc = new AlertService(life, _store, [_sub], _clock);
        return (svc, new AlertReminderSweep(life, _store, svc, quiet, _clock));
    }

    private static AlertPublication Pub(string tier, string fp = "f", DateTimeOffset? expires = null) =>
        new("p", "k", fp, tier, "s", new Dictionary<string, string>(), ExpiresAt: expires);

    [Fact]
    public async Task Nothing_due_sends_nothing_and_a_repeat_pass_is_idempotent()
    {
        var (svc, sweep) = Build();
        await svc.PublishAsync(Pub("red"), TestContext.Current.CancellationToken);
        Assert.Equal(0, await sweep.RunAsync(TestContext.Current.CancellationToken));
        _clock.Now = _clock.Now.AddMinutes(15);
        Assert.Equal(1, await sweep.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await sweep.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal("reminder", _sub.Seen[^1].Change.Kind);
    }

    [Fact]
    public async Task Red_reminders_repeat_every_fifteen_minutes()
    {
        var (svc, sweep) = Build();
        await svc.PublishAsync(Pub("red"), TestContext.Current.CancellationToken);
        var total = 0;
        for (var i = 0; i < 4; i++)
        {
            _clock.Now = _clock.Now.AddMinutes(15);
            total += await sweep.RunAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(4, total);
    }

    [Fact]
    public async Task Quiet_window_holds_yellow_but_not_red()
    {
        var (svc, sweep) = Build(quiet: _ => true);
        await svc.PublishAsync(Pub("yellow", "y"), TestContext.Current.CancellationToken);
        await svc.PublishAsync(Pub("red", "r"), TestContext.Current.CancellationToken);
        _clock.Now = _clock.Now.AddHours(5);
        Assert.Equal(1, await sweep.RunAsync(TestContext.Current.CancellationToken));
        Assert.Equal("r", _store.Alerts.Values.Single(a => a.ReminderCount == 1).Fingerprint);
    }

    [Fact]
    public async Task A_snooze_that_ends_reopens_the_alert()
    {
        var (svc, sweep) = Build();
        var id = (await svc.PublishAsync(Pub("yellow"), TestContext.Current.CancellationToken))!.Alert.AlertId;
        await ((IAlertActions)svc).SnoozeAsync(id, AlertActor.Owner("o"), _clock.Now.AddHours(1), TestContext.Current.CancellationToken);
        _clock.Now = _clock.Now.AddHours(1);
        await sweep.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(AlertState.Open, _store.Alerts[id].State);
        Assert.Contains(_sub.Seen, s => s.Change.Kind == "snooze_ended");
    }

    [Fact]
    public async Task A_lapsed_lower_tier_alert_expires_and_a_red_one_does_not()
    {
        var (svc, sweep) = Build();
        var soon = _clock.Now.AddHours(1);
        await svc.PublishAsync(Pub("yellow", "y", soon), TestContext.Current.CancellationToken);
        await svc.PublishAsync(Pub("red", "r", soon), TestContext.Current.CancellationToken);
        _clock.Now = soon;
        await sweep.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(AlertState.Expired, _store.Alerts.Values.Single(a => a.Fingerprint == "y").State);
        Assert.Equal(AlertState.Open, _store.Alerts.Values.Single(a => a.Fingerprint == "r").State);
    }

    [Fact]
    public async Task Yellow_escalates_to_red_when_the_policy_says_so()
    {
        var (svc, sweep) = Build(k => k == "yellow"
            ? AlertDefaultPolicies.For(k, _tiers) with { EscalateAfter = TimeSpan.FromHours(2), EscalateToTierKey = "red" }
            : AlertDefaultPolicies.For(k, _tiers));
        await svc.PublishAsync(Pub("yellow"), TestContext.Current.CancellationToken);
        _clock.Now = _clock.Now.AddHours(2);
        await sweep.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal("red", _store.Alerts.Values.Single().TierKey);
        Assert.Contains(_sub.Seen, s => s.Change.Kind == "escalated");
    }

    [Fact]
    public async Task One_bad_alert_does_not_stop_the_pass()
    {
        var (svc, sweep) = Build();
        await svc.PublishAsync(Pub("red", "a"), TestContext.Current.CancellationToken);
        await svc.PublishAsync(Pub("red", "b"), TestContext.Current.CancellationToken);
        _clock.Now = _clock.Now.AddMinutes(15);
        _sub.Throw = true;
        Assert.Equal(2, await sweep.RunAsync(TestContext.Current.CancellationToken));
    }
}

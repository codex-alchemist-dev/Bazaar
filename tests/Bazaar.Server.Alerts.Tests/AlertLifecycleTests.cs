using Bazaar.Server.Alerts;

namespace Bazaar.Server.Alerts.Tests;

public sealed class AlertLifecycleTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
    private static readonly AlertTierRegistry _tiers = AlertTierRegistry.Default;

    private static AlertTierPolicy Policy(string tier) => tier switch
    {
        "green" => new(null, 0, null, null, null, null, null, true),
        "yellow" => new(TimeSpan.FromHours(4), 6, null, TimeSpan.FromDays(1), 3, null, null, true),
        _ => new(TimeSpan.FromMinutes(15), 8, TimeSpan.FromHours(1), TimeSpan.FromHours(4), null, null, null, false),
    };

    private static AlertLifecycle Life(Func<string, AlertTierPolicy>? policy = null) => new(_tiers, policy ?? Policy, TimeSpan.FromHours(24));

    private static AlertPublication Pub(string tier = "yellow", string? owner = null, AlertSourceTrust trust = AlertSourceTrust.Clean, DateTimeOffset? expires = null) =>
        new("council", "council.escalation", "council:vote-1", tier, "vote:1", new Dictionary<string, string> { ["vote"] = "1" }, trust, "owner", owner, expires);

    private static AlertRecord Open(string tier = "yellow", string? owner = null) => Life().Publish(null, Pub(tier, owner), Guid.NewGuid(), _t0).Alert;

    private static AlertActor Human(params string[] roles) => new(AlertActorKind.Human, "h1", new HashSet<string>(roles));

    [Fact]
    public void Publish_opens_an_alert_and_schedules_the_first_reminder()
    {
        var r = Life().Publish(null, Pub("yellow"), Guid.NewGuid(), _t0);
        Assert.True(r.Created);
        Assert.Equal(AlertState.Open, r.Alert.State);
        Assert.Equal(_t0.AddHours(4), r.Alert.NextReminderAt);
    }

    [Fact]
    public void Green_has_no_reminders() => Assert.Null(Open("green").NextReminderAt);

    [Fact]
    public void Same_fingerprint_folds_into_the_open_alert()
    {
        var first = Open();
        var again = Life().Publish(first, Pub("yellow"), Guid.NewGuid(), _t0.AddMinutes(5));
        Assert.False(again.Created);
        Assert.False(again.TierRaised);
        Assert.Equal(first.AlertId, again.Alert.AlertId);
    }

    [Fact]
    public void A_higher_tier_raises_and_reopens_an_acknowledged_alert()
    {
        var acked = Life().Acknowledge(Open("yellow"), AlertActor.Owner("o"), _t0.AddMinutes(1));
        var r = Life().Publish(acked, Pub("red"), Guid.NewGuid(), _t0.AddMinutes(2));
        Assert.True(r.TierRaised);
        Assert.Equal("red", r.Alert.TierKey);
        Assert.Equal(AlertState.Open, r.Alert.State);
        Assert.Null(r.Alert.AckBy);
        Assert.Equal(_t0.AddMinutes(17), r.Alert.NextReminderAt);
    }

    [Fact]
    public void A_lower_tier_never_lowers_an_open_alert()
    {
        var red = Open("red");
        var r = Life().Publish(red, Pub("green"), Guid.NewGuid(), _t0.AddMinutes(1));
        Assert.Equal("red", r.Alert.TierKey);
    }

    [Fact]
    public void Taint_is_carried_and_never_cleared()
    {
        var hard = Life().Publish(null, Pub(trust: AlertSourceTrust.Hard), Guid.NewGuid(), _t0).Alert;
        var again = Life().Publish(hard, Pub(trust: AlertSourceTrust.Clean), Guid.NewGuid(), _t0.AddMinutes(1)).Alert;
        Assert.Equal(AlertSourceTrust.Hard, again.SourceTrust);
    }

    [Fact]
    public void Owner_may_acknowledge_and_the_reminder_clock_restarts_on_the_acknowledged_policy()
    {
        var a = Life().Acknowledge(Open("yellow"), AlertActor.Owner("o"), _t0.AddHours(1));
        Assert.Equal(AlertState.Acknowledged, a.State);
        Assert.Equal(_t0.AddHours(1).AddDays(1), a.NextReminderAt);
    }

    [Fact]
    public void Human_needs_the_owning_role()
    {
        Assert.Throws<AlertRuleException>(() => Life().Acknowledge(Open(), Human("viewer"), _t0));
        Assert.Equal(AlertState.Acknowledged, Life().Acknowledge(Open(), Human("owner"), _t0).State);
    }

    [Fact]
    public void Agent_may_acknowledge_its_own_yellow_but_never_red()
    {
        var agent = new AlertActor(AlertActorKind.Agent, "charles", new HashSet<string>());
        Assert.Equal(AlertState.Acknowledged, Life().Acknowledge(Open("yellow", "charles"), agent, _t0).State);
        Assert.Throws<AlertRuleException>(() => Life().Acknowledge(Open("red", "charles"), agent, _t0));
        Assert.Throws<AlertRuleException>(() => Life().ResolveByActor(Open("red", "charles"), agent, _t0));
    }

    [Fact]
    public void Agent_may_not_act_on_someone_elses_alert_or_a_hard_tainted_one()
    {
        var agent = new AlertActor(AlertActorKind.Agent, "charles", new HashSet<string>());
        Assert.Throws<AlertRuleException>(() => Life().Acknowledge(Open("yellow", "ada"), agent, _t0));
        var tainted = Life().Publish(null, Pub("yellow", "charles", AlertSourceTrust.Hard), Guid.NewGuid(), _t0).Alert;
        Assert.Throws<AlertRuleException>(() => Life().Acknowledge(tainted, agent, _t0));
    }

    [Fact]
    public void System_actor_may_not_acknowledge() =>
        Assert.Throws<AlertRuleException>(() => Life().Acknowledge(Open(), new AlertActor(AlertActorKind.System, "s", new HashSet<string>()), _t0));

    [Fact]
    public void Top_tier_is_snoozed_only_after_acknowledgement()
    {
        var owner = AlertActor.Owner("o");
        var red = Open("red");
        Assert.Throws<AlertRuleException>(() => Life().Snooze(red, owner, _t0.AddHours(1), _t0));
        var acked = Life().Acknowledge(red, owner, _t0);
        Assert.Equal(AlertState.Snoozed, Life().Snooze(acked, owner, _t0.AddHours(1), _t0).State);
    }

    [Fact]
    public void Snooze_is_capped_and_must_be_in_the_future()
    {
        var owner = AlertActor.Owner("o");
        Assert.Throws<AlertRuleException>(() => Life().Snooze(Open(), owner, _t0.AddHours(25), _t0));
        Assert.Throws<AlertRuleException>(() => Life().Snooze(Open(), owner, _t0, _t0));
    }

    [Fact]
    public void Snooze_wakes_back_to_open_when_it_ends()
    {
        var owner = AlertActor.Owner("o");
        var s = Life().Snooze(Open(), owner, _t0.AddHours(2), _t0);
        Assert.Equal(AlertState.Snoozed, Life().WakeFromSnooze(s, _t0.AddHours(1)).State);
        var woke = Life().WakeFromSnooze(s, _t0.AddHours(2));
        Assert.Equal(AlertState.Open, woke.State);
        Assert.Equal(_t0.AddHours(6), woke.NextReminderAt);
    }

    [Fact]
    public void Resolve_closes_and_stops_reminders_and_a_closed_alert_cannot_be_acknowledged()
    {
        var r = AlertLifecycle.ResolveByProducer(Open(), _t0.AddHours(1));
        Assert.Equal(AlertState.Resolved, r.State);
        Assert.Null(r.NextReminderAt);
        Assert.Throws<AlertRuleException>(() => Life().Acknowledge(r, AlertActor.Owner("o"), _t0));
    }

    [Fact]
    public void Publishing_after_resolution_opens_a_new_alert()
    {
        var resolved = AlertLifecycle.ResolveByProducer(Open(), _t0.AddHours(1));
        Assert.True(Life().Publish(resolved, Pub(), Guid.NewGuid(), _t0.AddHours(2)).Created);
    }

    [Fact]
    public void Silence_expires_a_lower_tier_but_never_the_top_tier()
    {
        var soon = _t0.AddHours(1);
        var y = Life().Publish(null, Pub("yellow", expires: soon), Guid.NewGuid(), _t0).Alert;
        var r = Life().Publish(null, Pub("red", expires: soon), Guid.NewGuid(), _t0).Alert;
        Assert.Equal(AlertState.Expired, Life().Expire(y, soon).State);
        Assert.Equal(AlertState.Open, Life().Expire(r, soon).State);
    }

    [Fact]
    public void Open_reminders_run_fast_then_slow_then_stop()
    {
        var life = Life();
        var a = Open("red");
        var now = _t0;
        for (var i = 0; i < 8; i++)
        {
            Assert.Equal(now.AddMinutes(15), a.NextReminderAt);
            now = a.NextReminderAt!.Value;
            a = life.MarkReminded(a, now);
        }

        Assert.Equal(now.AddHours(1), a.NextReminderAt);
        var noSlow = new AlertLifecycle(_tiers, t => Policy(t) with { OpenSlowInterval = null }, TimeSpan.FromHours(24));
        var b = noSlow.Publish(null, Pub("red"), Guid.NewGuid(), _t0).Alert with { ReminderCount = 8 };
        Assert.Null(noSlow.NextReminder(b, now));
    }

    [Fact]
    public void Acknowledged_reminders_stop_at_the_cap()
    {
        var life = Life();
        var a = life.Acknowledge(Open("yellow"), AlertActor.Owner("o"), _t0);
        for (var i = 0; i < 3; i++)
        {
            a = life.MarkReminded(a, a.NextReminderAt!.Value);
        }

        Assert.Null(a.NextReminderAt);
    }

    [Fact]
    public void Quiet_window_holds_yellow_but_never_the_top_tier()
    {
        var life = Life();
        var y = Open("yellow");
        var r = Open("red");
        Assert.False(life.ReminderDue(y, y.NextReminderAt!.Value, inQuietWindow: true));
        Assert.True(life.ReminderDue(y, y.NextReminderAt!.Value, inQuietWindow: false));
        Assert.True(life.ReminderDue(r, r.NextReminderAt!.Value, inQuietWindow: true));
        Assert.False(life.ReminderDue(r, r.NextReminderAt!.Value.AddTicks(-1), inQuietWindow: false));
    }

    [Fact]
    public void Quiet_flag_on_the_top_tier_policy_is_ignored()
    {
        var life = new AlertLifecycle(_tiers, t => Policy(t) with { QuietApplies = true }, TimeSpan.FromHours(24));
        var r = life.Publish(null, Pub("red"), Guid.NewGuid(), _t0).Alert;
        Assert.True(life.ReminderDue(r, r.NextReminderAt!.Value, inQuietWindow: true));
    }

    [Fact]
    public void Yellow_escalates_to_red_only_when_the_policy_says_so()
    {
        var y = Open("yellow");
        Assert.Equal("yellow", Life().ApplyEscalation(y, _t0.AddDays(2)).TierKey);
        var life = new AlertLifecycle(_tiers, t => t == "yellow" ? Policy(t) with { EscalateAfter = TimeSpan.FromHours(24), EscalateToTierKey = "red" } : Policy(t), TimeSpan.FromHours(24));
        Assert.Equal("yellow", life.ApplyEscalation(y, _t0.AddHours(23)).TierKey);
        var raised = life.ApplyEscalation(y, _t0.AddHours(24));
        Assert.Equal("red", raised.TierKey);
        Assert.Equal(raised.LastRaisedAt.AddMinutes(15), raised.NextReminderAt);
    }

    [Fact]
    public void An_acknowledged_alert_is_not_escalated()
    {
        var life = new AlertLifecycle(_tiers, t => Policy(t) with { EscalateAfter = TimeSpan.FromHours(1), EscalateToTierKey = "red" }, TimeSpan.FromHours(24));
        var a = life.Acknowledge(Open("yellow"), AlertActor.Owner("o"), _t0);
        Assert.Equal("yellow", life.ApplyEscalation(a, _t0.AddDays(3)).TierKey);
    }

    [Fact]
    public void Unknown_tier_is_refused() =>
        Assert.Throws<AlertRuleException>(() => Life().Publish(null, Pub("purple"), Guid.NewGuid(), _t0));
}

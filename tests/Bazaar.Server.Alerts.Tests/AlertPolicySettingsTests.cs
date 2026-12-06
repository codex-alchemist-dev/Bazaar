using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;
using Cdax.Settings;

namespace Bazaar.Server.Alerts.Tests;

/// <summary>The per-tier policy keys, the settings bridge and the GC min-lines bridge (docs/design/96 sections 6 and 11).</summary>
public sealed class AlertPolicySettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    /// <summary>A setting store over a dictionary: a name with a value reads it, the rest read their defaults.</summary>
    internal sealed class FakeSettingStore : ISettingStore
    {
        public Dictionary<string, object> Values { get; } = [];

        public bool Down { get; set; }

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default)
        {
            if (Down)
            {
                throw new InvalidOperationException("store down");
            }

            return Task.FromResult(Values.TryGetValue(key.Name, out var v) ? (T)v : key.Default);
        }

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static (AlertTierRegistry Tiers, AlertPolicySource Policies, FakeSettingStore Store, AlertSettingsBridge Bridge, FakeAlertStore Alerts) Build(AlertGcLines? lines = null)
    {
        var tiers = AlertTierRegistry.CreateShipped();
        var policies = new AlertPolicySource(tiers);
        var store = new FakeSettingStore();
        var alerts = new FakeAlertStore();
        return (tiers, policies, store, new AlertSettingsBridge(store, tiers, policies, alerts, lines), alerts);
    }

    [Fact]
    public void Every_shipped_tier_has_the_four_keys_with_the_doc_defaults()
    {
        foreach (var (tier, interval, max, escalation) in new[] { ("green", 0, 0, 0), ("yellow", 240, 6, 0), ("red", 15, 8, 15) })
        {
            var keys = AlertPolicySettings.For(tier)!;
            Assert.Equal($"alerts.policy.{tier}.reminder_interval_min", keys.ReminderIntervalMin.Name);
            Assert.Equal(interval, keys.ReminderIntervalMin.Default);
            Assert.Equal(max, keys.ReminderMax.Default);
            Assert.Equal(escalation, keys.EscalationMin.Default);
        }

        Assert.Equal(["in_client"], AlertPolicySettings.For("green")!.Channels.Default);
        Assert.Equal(["in_client", "gc"], AlertPolicySettings.For("yellow")!.Channels.Default);
        Assert.Equal(["in_client", "gc", "push", "email"], AlertPolicySettings.For("red")!.Channels.Default);
    }

    [Fact]
    public void The_wizard_names_all_have_keys_and_the_keys_are_in_the_contribution()
    {
        Assert.All(AlertPolicySettings.TierCatalogue, t => Assert.NotNull(AlertPolicySettings.For(t)));
        var names = new AlertSettingContribution().Settings.Select(s => s.Name).ToHashSet();
        Assert.Contains("alerts.policy.red.channels", names);
        Assert.Contains("alerts.notify.recipients", names);
        Assert.Equal(names.Count, new AlertSettingContribution().Settings.Count);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1441)]
    public void An_interval_outside_zero_to_a_day_is_refused(int minutes) =>
        Assert.NotNull(AlertPolicySettings.For("yellow")!.ReminderIntervalMin.CheckValue(JsonElement.Parse(minutes.ToString(System.Globalization.CultureInfo.InvariantCulture))));

    [Fact]
    public void A_name_that_may_be_the_top_tier_cannot_turn_its_interval_off()
    {
        Assert.NotNull(AlertPolicySettings.For("red")!.ReminderIntervalMin.CheckValue(JsonElement.Parse("0")));
        Assert.Null(AlertPolicySettings.For("red")!.ReminderIntervalMin.CheckValue(JsonElement.Parse("1")));
        Assert.Null(AlertPolicySettings.For("yellow")!.ReminderIntervalMin.CheckValue(JsonElement.Parse("0")));
    }

    [Theory]
    [InlineData("[\"in_client\",\"in_client\"]")]
    [InlineData("[\"Push\"]")]
    [InlineData("[\"\"]")]
    public void A_channel_list_with_repeats_or_bad_tokens_is_refused(string json) =>
        Assert.NotNull(AlertPolicySettings.For("red")!.Channels.CheckValue(JsonElement.Parse(json)));

    [Theory]
    [InlineData("[\"mail=owner@example.com\"]", true)]
    [InlineData("[\"mail\"]", false)]
    [InlineData("[\"=x\"]", false)]
    [InlineData("[\"mail=\"]", false)]
    public void Recipient_entries_are_channel_equals_recipient(string json, bool valid) =>
        Assert.Equal(valid, AlertSettings.NotifyRecipients.CheckValue(JsonElement.Parse(json)) is null);

    [Fact]
    public async Task Without_stored_values_the_bridge_gives_the_shipped_policy()
    {
        var (_, policies, _, bridge, _) = Build();
        await bridge.RefreshAsync(Ct);
        Assert.Equal(TimeSpan.FromMinutes(15), policies.PolicyFor("red").OpenInterval);
        Assert.Null(policies.PolicyFor("green").OpenInterval);
        Assert.Equal(TimeSpan.FromHours(4), policies.PolicyFor("yellow").OpenInterval);
        Assert.Equal(["in_client", "gc", "push", "email"], policies.PolicyFor("red").Channels);
    }

    [Fact]
    public async Task Stored_per_tier_values_reach_the_policy()
    {
        var (_, policies, store, bridge, _) = Build();
        var yellow = AlertPolicySettings.For("yellow")!;
        store.Values[yellow.ReminderIntervalMin.Name] = 60;
        store.Values[yellow.ReminderMax.Name] = 2;
        store.Values[yellow.Channels.Name] = (IReadOnlyList<string>)["in_client", "email"];
        store.Values[yellow.EscalationMin.Name] = 30;
        await bridge.RefreshAsync(Ct);

        var p = policies.PolicyFor("yellow");
        Assert.Equal(TimeSpan.FromHours(1), p.OpenInterval);
        Assert.Equal(2, p.OpenMax);
        Assert.Equal(["in_client", "email"], p.Channels);
        Assert.Equal(TimeSpan.FromMinutes(30), p.ChainEscalateAfter);
        Assert.True(p.QuietApplies);
    }

    [Fact]
    public async Task Zero_turns_a_non_top_tier_off()
    {
        var (_, policies, store, bridge, _) = Build();
        store.Values[AlertPolicySettings.For("yellow")!.ReminderIntervalMin.Name] = 0;
        await bridge.RefreshAsync(Ct);
        Assert.Null(policies.PolicyFor("yellow").OpenInterval);
    }

    [Fact]
    public void A_top_tier_that_would_be_silent_keeps_the_shipped_interval_and_ignores_the_quiet_window()
    {
        // green is the top tier of a two-tier registry whose shipped default is off. The floor holds anyway.
        var tiers = new AlertTierRegistry(AlertTierRegistry.FromKeys(["yellow", "green"]));
        var p = AlertPolicySource.Build("green", tiers, 0, 0, null, null, 0);
        Assert.Equal(TimeSpan.FromMinutes(15), p.OpenInterval);
        Assert.False(p.QuietApplies);
    }

    [Fact]
    public async Task The_yellow_escalate_to_red_setting_reaches_the_policy()
    {
        var (tiers, policies, store, bridge, _) = Build();
        store.Values[AlertSettings.YellowEscalateToRedHours.Name] = 24;
        await bridge.RefreshAsync(Ct);
        var p = policies.PolicyFor("yellow");
        Assert.Equal(TimeSpan.FromHours(24), p.EscalateAfter);
        Assert.Equal(tiers.Top.Key, p.EscalateToTierKey);
        Assert.Null(policies.PolicyFor("red").EscalateAfter);
    }

    [Fact]
    public async Task A_policy_change_applies_to_the_next_lifecycle_decision()
    {
        var (tiers, policies, store, bridge, _) = Build();
        var life = new AlertLifecycle(tiers, policies.PolicyFor, TimeSpan.FromHours(24));
        var alert = new AlertRecord(Guid.NewGuid(), "p", "k", "f", "red", AlertState.Open, "s", new Dictionary<string, string>(), AlertSourceTrust.Clean, "owner", null, _t0, null, null, null, null, null, null, 0, _t0);
        Assert.Equal(_t0.AddMinutes(15), life.NextReminder(alert, _t0));

        store.Values[AlertPolicySettings.For("red")!.ReminderIntervalMin.Name] = 5;
        await bridge.RefreshAsync(Ct);
        Assert.Equal(_t0.AddMinutes(5), life.NextReminder(alert, _t0));
    }

    [Fact]
    public async Task An_unreadable_store_keeps_the_last_good_policy()
    {
        var (_, policies, store, bridge, _) = Build();
        store.Values[AlertPolicySettings.For("red")!.ReminderIntervalMin.Name] = 5;
        await bridge.RefreshAsync(Ct);
        store.Down = true;
        await bridge.RefreshAsync(Ct);
        Assert.Equal(TimeSpan.FromMinutes(5), policies.PolicyFor("red").OpenInterval);
    }

    [Fact]
    public async Task Recipients_are_grouped_by_channel()
    {
        var (_, policies, store, bridge, _) = Build();
        store.Values[AlertSettings.NotifyRecipients.Name] = (IReadOnlyList<string>)["mail=a@example.com", "mail=b@example.com", "push=tok1", "mail=a@example.com"];
        await bridge.RefreshAsync(Ct);
        Assert.Equal(["a@example.com", "b@example.com"], policies.RecipientsFor("mail"));
        Assert.Equal(["tok1"], policies.RecipientsFor("push"));
        Assert.Empty(policies.RecipientsFor("sms"));
    }

    [Fact]
    public async Task The_tier_setting_replaces_the_registry()
    {
        var (tiers, policies, store, bridge, _) = Build();
        store.Values[AlertSettings.Tiers.Name] = (IReadOnlyList<string>)["green", "orange", "red", "black"];
        await bridge.RefreshAsync(Ct);

        Assert.Equal(["green", "orange", "red", "black"], tiers.Tiers.Select(t => t.Key));
        Assert.Equal("black", tiers.Top.Key);
        Assert.Equal("Bazaar.brush.alert.orange", tiers.Get("orange").ThemeToken);
        Assert.Equal("Orange", tiers.Get("orange").DisplayName);
        Assert.Equal(TimeSpan.FromHours(4), policies.PolicyFor("orange").OpenInterval);
        Assert.False(policies.PolicyFor("black").QuietApplies);
    }

    [Fact]
    public async Task A_tier_change_that_drops_a_tier_with_live_alerts_waits()
    {
        var (tiers, _, store, bridge, alerts) = Build();
        var live = new AlertRecord(Guid.NewGuid(), "p", "k", "f", "yellow", AlertState.Open, "s", new Dictionary<string, string>(), AlertSourceTrust.Clean, "owner", null, _t0, null, null, null, null, null, null, 0, _t0);
        alerts.Alerts[live.AlertId] = live;
        store.Values[AlertSettings.Tiers.Name] = (IReadOnlyList<string>)["green", "red"];
        await bridge.RefreshAsync(Ct);
        Assert.Equal(["green", "yellow", "red"], tiers.Tiers.Select(t => t.Key));

        alerts.Alerts[live.AlertId] = live with { State = AlertState.Resolved };
        await bridge.RefreshAsync(Ct);
        Assert.Equal(["green", "red"], tiers.Tiers.Select(t => t.Key));
    }

    [Theory]
    [InlineData("[\"green\"]")]
    [InlineData("[\"green\",\"green\"]")]
    [InlineData("[\"Green\",\"red\"]")]
    [InlineData("[\"a\",\"b\",\"c\",\"d\",\"e\",\"f\",\"g\"]")]
    public void The_tier_setting_refuses_a_bad_list(string json) =>
        Assert.NotNull(AlertSettings.Tiers.CheckValue(JsonElement.Parse(json)));

    [Fact]
    public async Task The_min_lines_setting_reaches_the_gc_lines()
    {
        var tiers = AlertTierRegistry.CreateShipped();
        var writer = new Writer();
        var head = new Head { Value = 100 };
        var lines = new AlertGcLines(writer, tiers, new General(Guid.NewGuid()), head, new AlertGcOptions(20));
        var store = new FakeSettingStore();
        var bridged = new AlertSettingsBridge(store, tiers, new AlertPolicySource(tiers), null, lines);

        var yellow = Yellow();
        await lines.DeliverAsync(Line(yellow), [yellow], Ct);
        Assert.Single(writer.Sent);

        // 10 messages later: busy under the shipped 20, quiet enough under a bridged 5.
        head.Value = 110;
        await lines.DeliverAsync(Line(Yellow()), [Yellow()], Ct);
        Assert.Single(writer.Sent);

        store.Values[AlertSettings.MinLinesBetween.Name] = 5;
        await bridged.RefreshAsync(Ct);
        await lines.DeliverAsync(Line(Yellow()), [Yellow()], Ct);
        Assert.Equal(2, writer.Sent.Count);
    }

    [Fact]
    public async Task A_tier_whose_channels_leave_out_gc_posts_no_gc_line()
    {
        var tiers = AlertTierRegistry.CreateShipped();
        var policies = new AlertPolicySource(tiers);
        var store = new FakeSettingStore();
        store.Values[AlertPolicySettings.For("yellow")!.Channels.Name] = (IReadOnlyList<string>)["in_client", "email"];
        await new AlertSettingsBridge(store, tiers, policies).RefreshAsync(Ct);
        var writer = new Writer();
        var lines = new AlertGcLines(writer, tiers, new General(Guid.NewGuid()), null, null, policies);

        var yellow = Yellow();
        await lines.DeliverAsync(Line(yellow), [yellow], Ct);
        await lines.OnAlertChangedAsync(yellow, new AlertEvent(yellow.AlertId, "opened", AlertActorKind.System, "alerts", _t0, null), Ct);
        Assert.Empty(writer.Sent);

        var red = Yellow() with { TierKey = "red" };
        await lines.DeliverAsync(Line(red), [red], Ct);
        Assert.Single(writer.Sent);
    }

    private static AlertRecord Yellow() =>
        new(Guid.NewGuid(), "p", "k", Guid.NewGuid().ToString("N"), "yellow", AlertState.Open, "s", new Dictionary<string, string>(), AlertSourceTrust.Clean, "owner", null, _t0, null, null, null, null, null, _t0.AddHours(4), 1, _t0);

    private static AlertReminderLine Line(AlertRecord a) => new("", [a.AlertId], new Dictionary<string, int> { [a.TierKey] = 1 }, false);

    private sealed class Writer : IGcLogWriter
    {
        public List<AppendRequest> Sent { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Sent.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Sent.Count + 100, Guid.NewGuid(), false, _t0));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class General(Guid? id) : Bazaar.Server.Setup.FirstRun.IGeneralGcReader
    {
        public Task<Guid?> GetGeneralGcIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
    }

    private sealed class Head : Bazaar.Server.Gc.Read.IGcLogReader
    {
        public long Value { get; set; }

        public IAsyncEnumerable<GcEvent> ReadAsync(Guid gcId, long afterSeq, int limit, GcPrincipal viewer, CancellationToken ct) => throw new NotSupportedException();

        public Task<long> GetHeadSeqAsync(Guid gcId, CancellationToken ct) => Task.FromResult(Value);
    }
}

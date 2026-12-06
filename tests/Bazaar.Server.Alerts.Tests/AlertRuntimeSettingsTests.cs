using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Alerts.Tests;

/// <summary>Every registered alerts.* setting is read, and a changed value changes behaviour (docs/design/96 section 11).</summary>
public sealed class AlertRuntimeSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private readonly AlertPolicySettingsTests.FakeSettingStore _settings = new();
    private readonly AlertTierRegistry _tiers = AlertTierRegistry.CreateShipped();
    private readonly AlertRuntimeSettings _runtime = new();
    private readonly FakeAlertStore _store = new();
    private readonly TestClock _clock = new(_t0);

    private AlertSettingsBridge Bridge(AlertGcLines? lines = null) =>
        new(_settings, _tiers, new AlertPolicySource(_tiers), _store, lines, null, _runtime);

    private AlertLifecycle Life() => new(_tiers, k => AlertDefaultPolicies.For(k, _tiers), TimeSpan.FromHours(24), _runtime);

    private static AlertPublication Pub(string tier, string fp = "f", string producer = "p") =>
        new(producer, "k", fp, tier, "s", new Dictionary<string, string>());

    [Fact]
    public async Task The_snooze_cap_setting_changes_the_longest_snooze()
    {
        var svc = new AlertService(Life(), _store, [], _clock, null, 60, _runtime);
        var published = await svc.PublishAsync(Pub("yellow"), Ct);
        var id = published!.Alert.AlertId;

        await Assert.ThrowsAsync<AlertRuleException>(async () => await svc.SnoozeAsync(id, AlertActor.Owner("o"), _clock.Now.AddHours(30), Ct));

        _settings.Values[AlertSettings.SnoozeMaxHours.Name] = 48;
        await Bridge().RefreshAsync(Ct);
        var snoozed = await svc.SnoozeAsync(id, AlertActor.Owner("o"), _clock.Now.AddHours(30), Ct);
        Assert.Equal(AlertState.Snoozed, snoozed.State);
    }

    [Fact]
    public async Task The_publish_cap_setting_changes_the_per_producer_limit()
    {
        var svc = new AlertService(Life(), _store, [], _clock, null, 60, _runtime);
        _settings.Values[AlertSettings.PublishPerMinute.Name] = 2;
        await Bridge().RefreshAsync(Ct);

        Assert.NotNull(await svc.PublishAsync(Pub("yellow", "a"), Ct));
        Assert.NotNull(await svc.PublishAsync(Pub("yellow", "b"), Ct));
        Assert.Null(await svc.PublishAsync(Pub("yellow", "c"), Ct));
        Assert.Equal(1, svc.OverflowCount);
        Assert.NotNull(await svc.PublishAsync(Pub("yellow", "d", "other"), Ct));
    }

    [Fact]
    public async Task The_quiet_window_setting_holds_back_yellow_but_not_red()
    {
        var life = Life();
        var svc = new AlertService(life, _store, [], _clock, null, 60, _runtime);
        var sweep = new AlertReminderSweep(life, _store, svc, null, _clock, null, null, _tiers, null, _runtime);
        await svc.PublishAsync(Pub("yellow", "y"), Ct);
        await svc.PublishAsync(Pub("red", "r"), Ct);
        _clock.Now = _t0.AddHours(5); // 13:00 UTC

        _settings.Values[AlertSettings.QuietWindow.Name] = "12:00-14:00";
        await Bridge().RefreshAsync(Ct);
        Assert.Equal(1, await sweep.RunAsync(Ct));
        Assert.Equal("r", _store.Alerts.Values.Single(a => a.ReminderCount == 1).Fingerprint);

        _settings.Values[AlertSettings.QuietWindow.Name] = "off";
        await Bridge().RefreshAsync(Ct);
        Assert.Equal(1, await sweep.RunAsync(Ct));
    }

    [Theory]
    [InlineData("22:00-06:00", 23, true)]
    [InlineData("22:00-06:00", 3, true)]
    [InlineData("22:00-06:00", 12, false)]
    [InlineData("12:00-14:00", 13, true)]
    [InlineData("12:00-14:00", 14, false)]
    public void The_quiet_window_may_wrap_midnight(string text, int hour, bool inside)
    {
        Assert.True(AlertQuietWindow.TryParse(text, out var window));
        Assert.Equal(inside, window!.Contains(new DateTimeOffset(2026, 11, 30, hour, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData("25:00-26:00")]
    [InlineData("12:00")]
    [InlineData("12:00-12:00")]
    public void A_bad_quiet_window_is_refused_by_the_key(string text) =>
        Assert.NotNull(AlertSettings.QuietWindow.CheckValue(System.Text.Json.JsonSerializer.SerializeToElement(text)));

    [Fact]
    public async Task The_hourly_reminder_cap_setting_folds_what_is_over_it_into_a_summary()
    {
        var life = Life();
        var svc = new AlertService(life, _store, [], _clock, null, 1000, _runtime);
        var sink = new Recording();
        var sweep = new AlertReminderSweep(life, _store, svc, null, _clock, null, [sink], _tiers, null, _runtime);
        for (var i = 0; i < 3; i++)
        {
            await svc.PublishAsync(Pub("yellow", $"y{i}"), Ct);
        }

        _settings.Values[AlertSettings.RemindersPerHourPerRecipient.Name] = 1;
        await Bridge().RefreshAsync(Ct);
        _clock.Now = _t0.AddHours(4);
        await sweep.RunAsync(Ct);

        // Three due, a budget of one line per hour: they fold into one summary.
        var line = Assert.Single(sink.Lines);
        Assert.True(line.IsSummary);
        Assert.Equal(3, line.AlertIds.Count);
    }

    [Theory]
    [InlineData(12, false)]
    [InlineData(1, true)]
    public async Task A_red_alert_reminded_every_fifteen_minutes_folds_to_a_summary_only_over_the_cap(int cap, bool folded)
    {
        var life = Life();
        var svc = new AlertService(life, _store, [], _clock, null, 1000, _runtime);
        var sink = new Recording();
        var sweep = new AlertReminderSweep(life, _store, svc, null, _clock, null, [sink], _tiers, null, _runtime);
        await svc.PublishAsync(Pub("red"), Ct);
        _settings.Values[AlertSettings.RemindersPerHourPerRecipient.Name] = cap;
        await Bridge().RefreshAsync(Ct);

        for (var i = 1; i <= 3; i++)
        {
            _clock.Now = _t0.AddMinutes(15 * i);
            await sweep.RunAsync(Ct);
        }

        Assert.Equal(3, sink.Lines.Count);
        Assert.Equal(folded, sink.Lines[^1].IsSummary);
    }

    [Fact]
    public async Task Emergency_interrupt_and_retention_are_read_into_the_runtime_settings()
    {
        Assert.False(_runtime.RedEmergencyInterrupt);
        Assert.Equal(365, _runtime.RetentionDays);
        _settings.Values[AlertSettings.RedEmergencyInterrupt.Name] = true;
        _settings.Values[AlertSettings.RetentionDays.Name] = 30;
        await Bridge().RefreshAsync(Ct);
        Assert.True(_runtime.RedEmergencyInterrupt);
        Assert.Equal(30, _runtime.RetentionDays);
    }

    [Fact]
    public async Task The_default_gc_setting_decides_whether_the_general_gc_is_the_fallback()
    {
        var writer = new Writer();
        var lines = new AlertGcLines(writer, _tiers, new General(Guid.NewGuid()));
        var bridge = Bridge(lines);
        var red = new AlertRecord(Guid.NewGuid(), "p", "k", "f", "red", AlertState.Open, "s", new Dictionary<string, string>(), AlertSourceTrust.Clean, "owner", null, _t0, null, null, null, null, null, _t0, 1, _t0);
        var line = new AlertReminderLine("", [red.AlertId], new Dictionary<string, int>(), false);

        await lines.DeliverAsync(line, [red], Ct);
        Assert.Single(writer.Sent);

        _settings.Values[AlertSettings.DefaultGc.Name] = "ops";
        await bridge.RefreshAsync(Ct);
        await lines.DeliverAsync(line, [red with { ReminderCount = 2 }], Ct);
        Assert.Single(writer.Sent);
    }

    [Fact]
    public void The_component_registers_the_gc_options_and_the_runtime_settings()
    {
        var services = new ServiceCollection();
        new AlertsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Equal(20, sp.GetRequiredService<AlertGcOptions>().MinLinesBetween);
        Assert.NotNull(sp.GetRequiredService<AlertRuntimeSettings>());
        Assert.NotNull(sp.GetRequiredService<IAlertSettingsRefresher>());
    }

    [Fact]
    public async Task With_a_settings_store_the_component_bridges_it()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Cdax.Settings.ISettingStore>(_settings);
        new AlertsComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        _settings.Values[AlertSettings.SnoozeMaxHours.Name] = 72;
        await sp.GetRequiredService<IAlertSettingsRefresher>().RefreshAsync(Ct);
        Assert.Equal(TimeSpan.FromHours(72), sp.GetRequiredService<AlertRuntimeSettings>().SnoozeMax);
    }

    private sealed class Recording : IAlertReminderSink
    {
        public List<AlertReminderLine> Lines { get; } = [];

        public ValueTask DeliverAsync(AlertReminderLine line, IReadOnlyList<AlertRecord> alerts, CancellationToken ct = default)
        {
            Lines.Add(line);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Writer : IGcLogWriter
    {
        public List<AppendRequest> Sent { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Sent.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Sent.Count, Guid.NewGuid(), false, _t0));
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class General(Guid? id) : Bazaar.Server.Setup.FirstRun.IGeneralGcReader
    {
        public Task<Guid?> GetGeneralGcIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
    }
}

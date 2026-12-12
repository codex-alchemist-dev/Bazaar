using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.SleepWake.Avalonia.Tests;

public sealed class SleepWakePaneTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Feed : ISleepWakeFeed
    {
        public SleepRead Next { get; set; } = new(SleepOutcome.Ok, Snapshot());

        public SleepActionResult ActionResult { get; set; } = new(SleepOutcome.Ok);

        public List<string> Calls { get; } = [];

        public ValueTask<SleepRead> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Next);

        public ValueTask<SleepActionResult> ForceWakeAsync(string serviceId, string reason, CancellationToken cancellationToken)
        {
            Calls.Add($"wake {serviceId} [{reason}]");
            return ValueTask.FromResult(ActionResult);
        }

        public ValueTask<SleepActionResult> SleepNowAsync(string serviceId, string reason, CancellationToken cancellationToken)
        {
            Calls.Add($"sleep {serviceId} [{reason}]");
            return ValueTask.FromResult(ActionResult);
        }
    }

    private static SleepSnapshot Snapshot(bool canForce = true) =>
        new(
            [
                new SleepRow("model-runtime", SleepPolicyKind.IdleTimeout, SleepStateKind.Running, _now, null, 2),
                new SleepRow("engine-bridge", SleepPolicyKind.ScheduledOnly, SleepStateKind.Sleeping, _now.AddHours(-2), _now.AddHours(3), 1),
                new SleepRow("gateway", SleepPolicyKind.Never, SleepStateKind.NeverSleeps, _now, null, 0),
                new SleepRow("sidecar", SleepPolicyKind.IdleTimeout, SleepStateKind.Failed, _now.AddHours(-1), null, 7, "wake timed out"),
                new SleepRow("sleepy", SleepPolicyKind.IdleTimeout, SleepStateKind.Waking, _now, null, 1),
                new SleepRow("pinned", SleepPolicyKind.Never, SleepStateKind.Running, _now, null, 0),
            ],
            canForce,
            _now);

    private static async Task<(SleepWakePaneViewModel Pane, Feed Feed)> Ready(bool canForce = true)
    {
        var feed = new Feed { Next = new SleepRead(SleepOutcome.Ok, Snapshot(canForce)) };
        var pane = new SleepWakePaneViewModel(feed);
        await pane.RefreshAsync(_ct);
        return (pane, feed);
    }

    private static void Pump(Window window)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static Window Show(Control view)
    {
        var window = new Window { Width = 900, Height = 1000, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool Has(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name);

    [Fact]
    public async Task Rows_that_need_a_person_come_first()
    {
        var (pane, _) = await Ready();

        Assert.Equal(["sidecar", "sleepy", "engine-bridge", "model-runtime", "pinned", "gateway"], pane.Rows.Select(r => r.ServiceId));
        Assert.Equal("1 asleep, 1 failed to wake, of 6 services", pane.StatusText);
    }

    [Fact]
    public async Task A_row_says_state_policy_next_wake_wake_count_and_reason_in_words()
    {
        var (pane, _) = await Ready();

        var asleep = SleepWakePaneViewModel.Describe(pane.Rows.Single(r => r.ServiceId == "engine-bridge"));
        var failed = SleepWakePaneViewModel.Describe(pane.Rows.Single(r => r.ServiceId == "sidecar"));

        Assert.Contains("engine-bridge: Asleep. It is stopped on purpose", asleep);
        Assert.Contains("Wakes on schedule only", asleep);
        Assert.Contains("Next scheduled wake 2026-11-30 15:00:00Z", asleep);
        Assert.Contains("1 wake in the last hour", asleep);
        Assert.Contains("7 wakes in the last hour", failed);
        Assert.Contains("Reason: wake timed out", failed);
    }

    [Fact]
    public async Task Force_wake_needs_the_servers_permission_a_reason_and_a_sleeping_or_failed_service()
    {
        var (pane, feed) = await Ready();
        var asleep = pane.Rows.Single(r => r.ServiceId == "engine-bridge");
        var running = pane.Rows.Single(r => r.ServiceId == "model-runtime");

        await pane.ForceWakeAsync(asleep, "  ", _ct);
        await pane.ForceWakeAsync(running, "because", _ct);
        Assert.Empty(feed.Calls);

        await pane.ForceWakeAsync(asleep, " need it ", _ct);
        Assert.Equal(["wake engine-bridge [need it]"], feed.Calls);
    }

    [Fact]
    public async Task A_viewer_the_server_did_not_allow_to_force_never_calls_the_actions()
    {
        var (pane, feed) = await Ready(canForce: false);

        await pane.ForceWakeAsync(pane.Rows.Single(r => r.ServiceId == "engine-bridge"), "why", _ct);
        await pane.SleepNowAsync(pane.Rows.Single(r => r.ServiceId == "model-runtime"), "why", _ct);

        Assert.Empty(feed.Calls);
        Assert.Equal("You may not force a wake or a sleep.", pane.Note);
    }

    [Fact]
    public async Task Sleep_now_is_refused_locally_for_a_never_policy_and_for_a_service_that_is_not_running()
    {
        var (pane, feed) = await Ready();

        await pane.SleepNowAsync(pane.Rows.Single(r => r.ServiceId == "pinned"), "why", _ct);
        await pane.SleepNowAsync(pane.Rows.Single(r => r.ServiceId == "engine-bridge"), "why", _ct);
        Assert.Empty(feed.Calls);

        await pane.SleepNowAsync(pane.Rows.Single(r => r.ServiceId == "model-runtime"), "why", _ct);
        Assert.Equal(["sleep model-runtime [why]"], feed.Calls);
    }

    [Fact]
    public async Task A_guard_veto_is_shown_with_its_reason()
    {
        var (pane, feed) = await Ready();
        feed.ActionResult = new SleepActionResult(SleepOutcome.Refused, "a lease is held");

        await pane.SleepNowAsync(pane.Rows.Single(r => r.ServiceId == "model-runtime"), "why", _ct);

        Assert.Equal("The server refused: a lease is held.", pane.Note);
    }

    [Theory]
    [InlineData(SleepOutcome.Denied, SleepWakePaneState.Denied)]
    [InlineData(SleepOutcome.ModuleAbsent, SleepWakePaneState.ModuleAbsent)]
    [InlineData(SleepOutcome.Unavailable, SleepWakePaneState.Unreachable)]
    public async Task A_failed_read_is_said_in_words_and_shows_no_row(SleepOutcome outcome, SleepWakePaneState state)
    {
        var pane = new SleepWakePaneViewModel(new Feed { Next = new SleepRead(outcome) });
        await pane.RefreshAsync(_ct);

        Assert.Equal(state, pane.State);
        Assert.Empty(pane.Rows);
        Assert.NotEqual("0 asleep, 0 failed to wake, of 0 services", pane.StatusText);
    }

    [Fact]
    public async Task Without_a_feed_the_sub_view_is_not_connected_and_forces_nothing()
    {
        var pane = new SleepWakePaneViewModel(null);
        await pane.RefreshAsync(_ct);

        Assert.Equal("Sleep and wake is not connected to this client.", pane.StatusText);
        Assert.False(pane.CanForce);
    }

    [AvaloniaFact]
    public async Task Buttons_appear_only_on_the_rows_they_apply_to()
    {
        var (pane, _) = await Ready();
        var window = Show(SleepWakePaneView.Create(pane));

        Assert.True(Has(window, "ForceWake_engine-bridge"));
        Assert.True(Has(window, "ForceWake_sidecar"));
        Assert.True(Has(window, "SleepNow_model-runtime"));
        Assert.False(Has(window, "SleepNow_pinned"));
        Assert.False(Has(window, "SleepNow_gateway"));
        Assert.False(Has(window, "ForceWake_model-runtime"));
        Assert.Equal("Force wake engine-bridge", AutomationProperties.GetName(Find<Button>(window, "ForceWake_engine-bridge")));
    }

    [AvaloniaFact]
    public async Task A_viewer_who_cannot_force_sees_no_buttons_and_no_reason_box()
    {
        var (pane, _) = await Ready(canForce: false);
        var window = Show(SleepWakePaneView.Create(pane));

        Assert.False(Has(window, "ReasonBox"));
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name?.StartsWith("ForceWake", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task Pressing_force_wake_sends_the_typed_reason()
    {
        var (pane, feed) = await Ready();
        var window = Show(SleepWakePaneView.Create(pane));

        Find<TextBox>(window, "ReasonBox").Text = "maintenance check";
        Pump(window);
        Find<Button>(window, "ForceWake_engine-bridge").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();
        Pump(window);

        Assert.Equal(["wake engine-bridge [maintenance check]"], feed.Calls);
    }

    [AvaloniaFact]
    public async Task Every_state_is_a_word()
    {
        var (pane, _) = await Ready();
        var window = Show(SleepWakePaneView.Create(pane));

        var words = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "StateWord").Select(t => t.Text ?? string.Empty).ToArray();

        Assert.Equal(["Failed to wake", "Waking", "Asleep", "Running", "Running", "Never sleeps"], words);
    }

    [Fact]
    public void The_module_is_optional_and_registers_the_pane_and_the_ksleep_mnemonic()
    {
        var module = new SleepWakePaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext().With<ISleepWakeFeed>(new Feed()));

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PaneKinds.SleepWake], registry.Kinds);
        Assert.Equal(["ksleep"], SleepWakePaneModule.Commands.Select(c => c.Mnemonic));
        var pane = Assert.IsType<SleepWakePaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.SleepWake, string.Empty, string.Empty, JsonElement.Parse("{}"))));
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
    }

    [AvaloniaFact]
    public async Task Rows_are_raised_cards_that_follow_a_theme_change()
    {
        const string key = "Bazaar.brush.color.surface.raised";
        var first = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#102030"));
        global::Avalonia.Application.Current!.Resources[key] = first;
        try
        {
            var (pane, _) = await Ready();
            var window = Show(SleepWakePaneView.Create(pane));
            var row = Find<Border>(window, "Row_engine-bridge");
            Assert.Same(first, row.Background);

            var next = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#304050"));
            global::Avalonia.Application.Current.Resources[key] = next;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Same(next, row.Background);
        }
        finally
        {
            global::Avalonia.Application.Current!.Resources.Remove(key);
        }
    }
}

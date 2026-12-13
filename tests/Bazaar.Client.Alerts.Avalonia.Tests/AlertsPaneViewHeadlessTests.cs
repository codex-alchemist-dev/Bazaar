using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Alerts;
using Bazaar.Contracts.Panes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Alerts.Avalonia.Tests;

public sealed class AlertsPaneViewHeadlessTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private sealed class Feed : IAlertFeed
    {
        public AlertFeedSnapshot Snapshot { get; set; } = AlertFeedSnapshot.Of(AlertFeedStatus.Available);

        public AlertActionResult Result { get; set; } = new(AlertActionOutcome.Done);

        public List<string> Calls { get; } = [];

        public ValueTask<AlertFeedSnapshot> ListAsync(CancellationToken cancellationToken)
        {
            Calls.Add("list");
            return ValueTask.FromResult(Snapshot);
        }

        public ValueTask<AlertActionResult> AcknowledgeAsync(Guid alertId, CancellationToken cancellationToken)
        {
            Calls.Add("ack " + alertId.ToString("N"));
            return ValueTask.FromResult(Result);
        }

        public ValueTask<AlertActionResult> SnoozeAsync(Guid alertId, DateTimeOffset until, CancellationToken cancellationToken)
        {
            Calls.Add("snooze " + alertId.ToString("N"));
            return ValueTask.FromResult(Result);
        }

        public ValueTask<AlertActionResult> ResolveAsync(Guid alertId, CancellationToken cancellationToken)
        {
            Calls.Add("resolve " + alertId.ToString("N"));
            return ValueTask.FromResult(Result);
        }
    }

    private static AlertDto Dto(string tier, int rank, string state = "open", bool canAct = true, string kind = "council.escalation") =>
        new(Guid.NewGuid(), "council", kind, tier, char.ToUpperInvariant(tier[0]) + tier[1..], rank, "Bazaar.brush.alert." + tier, state, "vote:1",
            new Dictionary<string, string> { ["vote"] = "v-17" }, "clean", _now, null, 0, canAct);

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
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool Has(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name);

    private static string[] Texts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();

    [AvaloniaFact]
    public async Task Rows_show_the_tier_word_the_line_and_the_state_highest_tier_first()
    {
        var yellow = Dto("yellow", 2);
        var red = Dto("red", 3);
        var feed = new Feed { Snapshot = new AlertFeedSnapshot(AlertFeedStatus.Available, [yellow, red]) };
        var pane = new AlertsPaneViewModel(feed, new FakeTimeProvider(_now));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        var window = Show(AlertsPaneView.Create(pane));

        var list = Find<StackPanel>(window, "AlertList");
        Assert.Equal([$"AlertRow_{red.Id:N}", $"AlertRow_{yellow.Id:N}"], list.Children.OfType<Border>().Select(b => b.Name));
        var texts = Texts(window);
        Assert.Contains("Red", texts);
        Assert.Contains("Yellow", texts);
        Assert.Contains("Council vote escalated to you · vote v-17", texts);
        Assert.Contains("Open", texts);
        Assert.Equal("2 open: 1 Red, 1 Yellow", Find<TextBlock>(window, "AlertsStatus").Text);
        Assert.True(Has(window, "AlertSummaryTile"));
    }

    [AvaloniaFact]
    public async Task Controls_follow_the_state_and_the_servers_can_act_flag()
    {
        var open = Dto("yellow", 2);
        var acknowledged = Dto("red", 3, "acknowledged");
        var snoozed = Dto("green", 1, "snoozed");
        var locked = Dto("yellow", 2, canAct: false);
        var feed = new Feed { Snapshot = new AlertFeedSnapshot(AlertFeedStatus.Available, [open, acknowledged, snoozed, locked]) };
        var pane = new AlertsPaneViewModel(feed, new FakeTimeProvider(_now));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        var window = Show(AlertsPaneView.Create(pane));

        Assert.True(Has(window, $"Acknowledge_{open.Id:N}"));
        Assert.True(Has(window, $"Snooze_1_h_{open.Id:N}"));
        Assert.True(Has(window, $"Snooze_4_h_{open.Id:N}"));
        Assert.True(Has(window, $"Resolve_{open.Id:N}"));
        Assert.False(Has(window, $"Acknowledge_{acknowledged.Id:N}"));
        Assert.True(Has(window, $"Snooze_1_h_{acknowledged.Id:N}"));
        Assert.False(Has(window, $"Snooze_1_h_{snoozed.Id:N}"));
        Assert.True(Has(window, $"Resolve_{snoozed.Id:N}"));
        Assert.False(Has(window, $"Acknowledge_{locked.Id:N}"));
        Assert.False(Has(window, $"Resolve_{locked.Id:N}"));
    }

    [AvaloniaFact]
    public async Task Pressing_acknowledge_asks_the_server_and_redraws_the_row()
    {
        var open = Dto("yellow", 2);
        var feed = new Feed { Snapshot = new AlertFeedSnapshot(AlertFeedStatus.Available, [open]), Result = new AlertActionResult(AlertActionOutcome.Done, open with { State = "acknowledged" }) };
        var pane = new AlertsPaneViewModel(feed, new FakeTimeProvider(_now));
        await pane.RefreshAsync(TestContext.Current.CancellationToken);
        var window = Show(AlertsPaneView.Create(pane));

        Find<Button>(window, $"Acknowledge_{open.Id:N}").RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Task.Yield();
        Pump(window);

        Assert.Contains($"ack {open.Id:N}", feed.Calls);
        Assert.False(Has(window, $"Acknowledge_{open.Id:N}"));
        Assert.Contains("Acknowledged", Texts(window));
        Assert.Equal("No open alerts", Find<TextBlock>(window, "AlertsStatus").Text);
    }

    [AvaloniaFact]
    public async Task The_view_reads_the_list_when_it_first_appears()
    {
        var feed = new Feed { Snapshot = new AlertFeedSnapshot(AlertFeedStatus.Available, [Dto("red", 3)]) };
        var pane = new AlertsPaneViewModel(feed, new FakeTimeProvider(_now));

        var window = Show(AlertsPaneView.Create(pane));
        await Task.Yield();
        Pump(window);

        Assert.Equal(["list"], feed.Calls);
        Assert.Single(Find<StackPanel>(window, "AlertList").Children);
    }

    [AvaloniaFact]
    public async Task A_server_without_alerts_shows_the_plain_message_and_no_tile_or_rows()
    {
        var feed = new Feed { Snapshot = AlertFeedSnapshot.Of(AlertFeedStatus.ModuleAbsent) };
        var pane = new AlertsPaneViewModel(feed);
        await pane.RefreshAsync(TestContext.Current.CancellationToken);

        var window = Show(AlertsPaneView.Create(pane));

        Assert.Equal("This server has no alerts module.", Find<TextBlock>(window, "AlertsStatus").Text);
        Assert.False(Has(window, "AlertSummaryTile"));
        Assert.Empty(Find<StackPanel>(window, "AlertList").Children);
        Assert.Null(AlertSummaryTile.Create(pane.Summary));
    }

    [AvaloniaFact]
    public void The_badge_takes_its_colour_from_the_tiers_theme_token_and_always_carries_the_word()
    {
        var red = new SolidColorBrush(Color.Parse("#CC0000"));
        Application.Current!.Resources["Bazaar.brush.alert.red"] = red;
        try
        {
            var badge = AlertTierBadge.Create("Red", "Bazaar.brush.alert.red", "red");
            var window = Show(badge);

            Assert.Same(red, Find<Border>(window, "TierSwatch").Background);
            Assert.Equal("Red", Find<TextBlock>(window, "TierName").Text);
        }
        finally
        {
            Application.Current.Resources.Remove("Bazaar.brush.alert.red");
        }
    }

    [AvaloniaFact]
    public void A_theme_without_the_alert_token_falls_back_to_the_health_colour_then_to_text()
    {
        var failing = new SolidColorBrush(Color.Parse("#AA0011"));
        Application.Current!.Resources["Bazaar.brush.color.health.failing.background"] = failing;
        try
        {
            Assert.Same(failing, Find<Border>(Show(AlertTierBadge.Create("Red", "Bazaar.brush.alert.red", "red")), "TierSwatch").Background);

            Application.Current.Resources.Remove("Bazaar.brush.color.health.failing.background");
            // No token resolves, so the swatch stays unset (it draws nothing) and the tier word carries the meaning alone.
            var none = Find<Border>(Show(AlertTierBadge.Create("Blue", "Bazaar.brush.alert.blue", "blue")), "TierSwatch").Background;
            Assert.Null(none);
        }
        finally
        {
            Application.Current.Resources.Remove("Bazaar.brush.color.health.failing.background");
        }
    }

    [Fact]
    public void The_module_registers_the_pane_kind_its_command_and_a_view()
    {
        var registry = new PaneRegistry();
        var module = new AlertsPaneModule();
        module.Register(registry, new PaneModuleContext().With<IAlertFeed>(new Feed()));

        Assert.Equal([PaneKinds.Alerts], registry.Kinds);
        var pane = Assert.IsType<AlertsPaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.Alerts, "Alerts", string.Empty, System.Text.Json.JsonElement.Parse("{}"))));
        Assert.Equal("Alerts", pane.Title);
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
        Assert.Equal(PaneKinds.Alerts, module.Manifest.PaneKinds.Single());
        Assert.Equal(["nav.alerts"], module.Manifest.Commands);
    }
}

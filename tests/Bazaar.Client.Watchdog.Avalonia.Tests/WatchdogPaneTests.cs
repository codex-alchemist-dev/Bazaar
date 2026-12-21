using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Contracts.Modules;
using Bazaar.Contracts.Panes;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Watchdog.Avalonia.Tests;

public sealed class WatchdogPaneTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Feed : IWatchdogFeed
    {
        public WatchdogRead Next { get; set; } = new(WatchdogOutcome.Ok, Snapshot(_now));

        public ValueTask<WatchdogRead> ReadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Next);
    }

    private static WatchdogRow Row(string service, LivenessKind liveness, bool critical = false, string version = "0.1.1+aaa", double silent = 0) =>
        new(service, "i1", liveness, _now, version, silent, 60, critical);

    private static WatchdogSnapshot Snapshot(DateTimeOffset at) =>
        new(
            [
                Row("gc-listener", LivenessKind.Alive),
                Row("turn-runner", LivenessKind.Silent, critical: true, silent: 95),
                Row("sidecar", LivenessKind.Suspended),
                Row("late-service", LivenessKind.Unseen),
                Row("model-host", LivenessKind.Starting),
            ],
            new Dictionary<string, IReadOnlyList<string>> { ["gc-listener"] = ["0.1.1+aaa", "0.1.2+bbb"], ["turn-runner"] = ["0.1.1+aaa"] },
            at);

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
        var window = new Window { Width = 900, Height = 900, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static string[] Texts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();

    [Fact]
    public async Task Rows_are_worst_first_with_silent_ahead_of_everything()
    {
        var pane = new WatchdogPaneViewModel(new Feed(), new FakeTimeProvider(_now));
        await pane.RefreshAsync(_ct);

        Assert.Equal(["turn-runner", "model-host", "late-service", "sidecar", "gc-listener"], pane.Rows.Select(r => r.ServiceId));
        Assert.Equal("1 silent of 5 instances", pane.StatusText);
    }

    [Fact]
    public void An_unseen_service_is_never_called_silent()
    {
        Assert.Equal("Not seen yet", WatchdogWords.Word(LivenessKind.Unseen));
        Assert.Contains("not the same as stopped", WatchdogWords.Meaning(LivenessKind.Unseen));
        Assert.Contains("on purpose", WatchdogWords.Meaning(LivenessKind.Suspended));
    }

    [Fact]
    public async Task A_silent_row_says_how_long_and_the_limit()
    {
        var pane = new WatchdogPaneViewModel(new Feed(), new FakeTimeProvider(_now));
        await pane.RefreshAsync(_ct);

        var line = WatchdogPaneViewModel.Describe(pane.Rows[0]);

        Assert.Contains("turn-runner (i1), version 0.1.1+aaa: Silent for 95 s (limit 60 s).", line);
    }

    [Fact]
    public async Task An_old_reading_is_labelled_not_current()
    {
        var clock = new FakeTimeProvider(_now);
        var pane = new WatchdogPaneViewModel(new Feed(), clock);
        await pane.RefreshAsync(_ct);

        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.True(pane.IsStale);
        Assert.EndsWith("This reading is old and may not be current.", pane.StatusText, StringComparison.Ordinal);
        Assert.Equal("Checked 5 min ago", pane.ReadingAge);
    }

    [Fact]
    public async Task A_failed_read_keeps_the_last_rows_and_says_they_may_be_out_of_date()
    {
        var feed = new Feed();
        var pane = new WatchdogPaneViewModel(feed, new FakeTimeProvider(_now));
        await pane.RefreshAsync(_ct);

        feed.Next = new WatchdogRead(WatchdogOutcome.Unavailable);
        await pane.RefreshAsync(_ct);

        Assert.Equal(WatchdogPaneState.Unreachable, pane.State);
        Assert.Equal(5, pane.Rows.Count);
        Assert.Contains("may be out of date", pane.StatusText);
    }

    [Theory]
    [InlineData(WatchdogOutcome.Denied, WatchdogPaneState.Denied, "The server did not let you read the watchdog.")]
    [InlineData(WatchdogOutcome.ModuleAbsent, WatchdogPaneState.ModuleAbsent, "This server has no watchdog module.")]
    public async Task A_refused_or_absent_module_is_said_in_words_and_shows_no_row(WatchdogOutcome outcome, WatchdogPaneState state, string text)
    {
        var pane = new WatchdogPaneViewModel(new Feed { Next = new WatchdogRead(outcome) });
        await pane.RefreshAsync(_ct);

        Assert.Equal(state, pane.State);
        Assert.Equal(text, pane.StatusText);
        Assert.Empty(pane.Rows);
    }

    [Fact]
    public async Task Without_a_feed_the_sub_view_is_not_connected()
    {
        var pane = new WatchdogPaneViewModel(null);
        await pane.RefreshAsync(_ct);

        Assert.Equal("The watchdog is not connected to this client.", pane.StatusText);
    }

    [AvaloniaFact]
    public async Task Each_state_is_a_word_and_the_view_has_no_restart_or_kill_control()
    {
        var pane = new WatchdogPaneViewModel(new Feed(), new FakeTimeProvider(_now));
        await pane.RefreshAsync(_ct);
        var window = Show(WatchdogPaneView.Create(pane));

        var words = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Name == "LivenessWord").Select(t => t.Text ?? string.Empty).ToArray();
        Assert.Equal(["Silent", "Starting", "Not seen yet", "Suspended", "Alive"], words);
        Assert.Equal(["RefreshButton"], window.GetVisualDescendants().OfType<Button>().Select(b => b.Name));
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Name == "CriticalTag");
        Assert.Contains(Texts(window), t => t.StartsWith("gc-listener runs more than one version", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task The_view_reads_the_feed_when_it_first_appears_and_names_each_row_for_screen_readers()
    {
        var pane = new WatchdogPaneViewModel(new Feed(), new FakeTimeProvider(_now));
        var window = Show(WatchdogPaneView.Create(pane));
        await Task.Yield();
        Pump(window);

        var row = Find<Border>(window, "Row_turn-runner_i1");
        Assert.Contains("Silent for 95 s", global::Avalonia.Automation.AutomationProperties.GetName(row));
    }

    [Fact]
    public void The_module_is_optional_and_registers_the_pane_and_the_kwatch_mnemonic()
    {
        var module = new WatchdogPaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext().With<IWatchdogFeed>(new Feed()));

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PaneKinds.Watchdog], registry.Kinds);
        Assert.Equal(["kwatch"], WatchdogPaneModule.Commands.Select(c => c.Mnemonic));
        var pane = Assert.IsType<WatchdogPaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.Watchdog, string.Empty, string.Empty, JsonElement.Parse("{}"))));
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
            var pane = new WatchdogPaneViewModel(new Feed(), new FakeTimeProvider(_now));
            await pane.RefreshAsync(_ct);
            var window = Show(WatchdogPaneView.Create(pane));
            var row = Find<Border>(window, "Row_turn-runner_i1");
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

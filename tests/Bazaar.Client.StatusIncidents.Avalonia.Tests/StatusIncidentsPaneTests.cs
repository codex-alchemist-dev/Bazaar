using System.Text.Json;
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
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.StatusIncidents.Avalonia.Tests;

public sealed class StatusIncidentsPaneTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly Guid _draftId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private sealed class Port : IStatusIncidentsPort
    {
        public StatusOverview Overview { get; set; } = Default();

        public StatusOutcome OverviewOutcome { get; set; } = StatusOutcome.Ok;

        public LintReport Lint { get; set; } = new(true, []);

        public StatusOutcome LintOutcome { get; set; } = StatusOutcome.Ok;

        public StatusOutcome PublishOutcome { get; set; } = StatusOutcome.Ok;

        public List<string> Calls { get; } = [];

        public ValueTask<StatusResult<StatusOverview>> OverviewAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(OverviewOutcome == StatusOutcome.Ok ? StatusResult.Ok(Overview) : StatusResult.Of<StatusOverview>(OverviewOutcome));

        public ValueTask<StatusResult<LintReport>> LintAsync(Guid incidentId, string message, CancellationToken cancellationToken)
        {
            Calls.Add("lint " + message);
            return ValueTask.FromResult(LintOutcome == StatusOutcome.Ok ? StatusResult.Ok(Lint) : StatusResult.Of<LintReport>(LintOutcome));
        }

        public ValueTask<StatusResult<DraftIncident>> SaveUpdateAsync(Guid incidentId, int seq, PhaseKind phase, string message, CancellationToken cancellationToken)
        {
            Calls.Add("save " + message);
            return ValueTask.FromResult(StatusResult.Ok(Draft() with { Updates = [new DraftUpdate(seq, phase, message)] }));
        }

        public ValueTask<StatusResult<PublishPreview>> PreviewAsync(Guid incidentId, CancellationToken cancellationToken)
        {
            Calls.Add("preview");
            return ValueTask.FromResult(StatusResult.Ok(new PublishPreview(incidentId, "hash-1", "Core service: degraded", [new DiffLine('-', "all operational"), new DiffLine('+', "Core service: degraded")], _now, _now.AddMinutes(20))));
        }

        public ValueTask<StatusResult<DraftIncident>> PublishAsync(Guid incidentId, string contentHash, CancellationToken cancellationToken)
        {
            Calls.Add("publish " + contentHash);
            return ValueTask.FromResult(PublishOutcome == StatusOutcome.Ok ? StatusResult.Ok(Draft()) : StatusResult.Of<DraftIncident>(PublishOutcome, ["url-not-allowed"]));
        }
    }

    private static DraftIncident Draft(DraftOrigin origin = DraftOrigin.User) =>
        new(_draftId, "Chat is slow", origin, ["Messaging"], [new DraftUpdate(1, PhaseKind.Investigating, "We are investigating a problem affecting Messaging.")]);

    private static StatusOverview Default(StatusRights? rights = null, DraftOrigin origin = DraftOrigin.User) =>
        new(
            [new ComponentLine("c1", "Core service", ComponentStateKind.Operational, null, false), new ComponentLine("c2", "Messaging", ComponentStateKind.Degraded, "status unknown", false)],
            [Draft(origin)],
            [new MaintenanceLine(Guid.NewGuid(), "Upgrade", _now.AddDays(1), _now.AddDays(1).AddHours(1), ["Core service"])],
            [new SinkFreshness("github-pages", _now.AddMinutes(-90), 2, "http-502", true)],
            rights ?? new StatusRights(true, true, true),
            TimeSpan.FromMinutes(20));

    private static StatusIncidentsPaneViewModel Pane(Port? port, bool publishView = false) => new(port, new FakeTimeProvider(_now), publishView);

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
        var window = new Window { Width = 900, Height = 1200, Content = view };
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

    private static void Click(Window window, string name)
    {
        Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
    }

    private static async Task<StatusIncidentsPaneViewModel> Ready(Port port)
    {
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);
        pane.Select(pane.Overview!.Drafts[0]);
        return pane;
    }

    [Fact]
    public async Task Without_a_port_the_pane_is_not_connected_and_publishes_nothing()
    {
        var pane = Pane(null);
        await pane.RefreshAsync(_ct);
        await pane.PublishAsync(_ct);

        Assert.Equal(StatusPaneState.NotConnected, pane.State);
        Assert.False(pane.CanPublish);
    }

    [Fact]
    public async Task Publish_needs_a_passing_lint_a_saved_text_and_the_preview_of_that_text()
    {
        var port = new Port();
        var pane = await Ready(port);
        Assert.False(pane.CanPublish);

        await pane.EditAsync("We are investigating.", _ct);
        Assert.False(pane.CanPublish);
        await pane.SaveAsync(_ct);
        Assert.False(pane.CanPublish);
        await pane.PreviewAsync(_ct);
        Assert.True(pane.CanPublish);

        await pane.EditAsync("We are investigating a slow chat.", _ct);
        Assert.False(pane.CanPublish);
        Assert.Null(pane.Preview);

        await pane.SaveAsync(_ct);
        await pane.PreviewAsync(_ct);
        await pane.PublishAsync(_ct);

        Assert.Equal("publish hash-1", port.Calls.Last());
    }

    [Fact]
    public async Task A_publish_without_a_preview_is_refused_locally()
    {
        var port = new Port();
        var pane = await Ready(port);
        await pane.EditAsync("text", _ct);
        await pane.SaveAsync(_ct);

        await pane.PublishAsync(_ct);

        Assert.DoesNotContain(port.Calls, c => c.StartsWith("publish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_linter_that_cannot_be_reached_counts_as_a_failed_lint()
    {
        var port = new Port { LintOutcome = StatusOutcome.Unavailable };
        var pane = await Ready(port);

        await pane.EditAsync("text", _ct);
        await pane.SaveAsync(_ct);

        Assert.False(pane.Lint!.Passed);
        Assert.Equal(["linter-unavailable"], pane.Lint.Rules);
        Assert.DoesNotContain(port.Calls, c => c.StartsWith("save", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_lint_blocks_save_and_names_the_rule_not_the_text()
    {
        var port = new Port { Lint = new LintReport(false, ["agent-name"]) };
        var pane = await Ready(port);

        await pane.EditAsync("Bob broke it", _ct);
        await pane.SaveAsync(_ct);

        Assert.Equal(["agent-name"], pane.Lint!.Rules);
        Assert.DoesNotContain(port.Calls, c => c.StartsWith("save", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_viewer_without_the_publish_right_never_publishes_and_one_without_the_draft_right_never_edits()
    {
        var port = new Port { Overview = Default(new StatusRights(false, false, false)) };
        var pane = await Ready(port);

        await pane.EditAsync("text", _ct);

        Assert.DoesNotContain(port.Calls, c => c.StartsWith("lint", StringComparison.Ordinal));
        Assert.False(pane.CanPublish);
    }

    [Theory]
    [InlineData(StatusOutcome.ApprovalPending, "Waiting for the owner's approval. Nothing went out.")]
    [InlineData(StatusOutcome.LintBlocked, "The server's linter blocked the text: url-not-allowed")]
    [InlineData(StatusOutcome.Unavailable, "The server could not be reached. Nothing went out.")]
    public async Task The_servers_refusal_is_shown_in_words_and_the_draft_stays_open(StatusOutcome outcome, string note)
    {
        var port = new Port { PublishOutcome = outcome };
        var pane = await Ready(port);
        await pane.EditAsync("text", _ct);
        await pane.SaveAsync(_ct);
        await pane.PreviewAsync(_ct);

        await pane.PublishAsync(_ct);

        Assert.Equal(note, pane.Note);
        Assert.NotNull(pane.Selected);
    }

    [Fact]
    public async Task Sink_lines_say_stale_failing_and_keeps_history_in_words()
    {
        var port = new Port();
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);

        var line = pane.SinkLine(pane.Overview!.Sinks[0]);

        Assert.Contains("last published 1 h ago (stale", line);
        Assert.Contains("failing: 2 in a row, http-502", line);
        Assert.Contains("keeps history", line);
    }

    [Fact]
    public async Task A_denied_overview_is_an_error_not_an_empty_page()
    {
        var pane = Pane(new Port { OverviewOutcome = StatusOutcome.Denied });
        await pane.RefreshAsync(_ct);

        Assert.Equal(StatusPaneState.Denied, pane.State);
        Assert.Null(pane.Overview);
    }

    [AvaloniaFact]
    public async Task The_overview_shows_component_words_the_kodo_marker_sinks_and_maintenance()
    {
        var port = new Port { Overview = Default(origin: DraftOrigin.KodoSuggestion) };
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);

        var window = Show(StatusIncidentsPaneView.Create(pane));
        var texts = Texts(window);

        Assert.Contains("Core service: Operational", texts);
        Assert.Contains("Messaging: Degraded (status unknown)", texts);
        Assert.Contains("Suggested, template only", texts);
        Assert.True(Has(window, "SinkLine"));
        Assert.True(Has(window, "MaintenanceLine"));
    }

    [AvaloniaFact]
    public async Task Editing_a_draft_shows_the_lint_rules_then_the_exact_preview_and_the_diff()
    {
        var port = new Port { Lint = new LintReport(false, ["email-address"]) };
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);
        var window = Show(StatusIncidentsPaneView.Create(pane));

        Click(window, $"Edit_{_draftId:N}");
        Find<TextBox>(window, "EditorBox").Text = "mail me at x@y.z";
        Click(window, "CheckButton");
        await Task.Yield();
        Pump(window);

        Assert.Contains("Linter blocked: email-address", Texts(window));
        Assert.False(Find<Button>(window, "SaveButton").IsEnabled);
        Assert.False(Find<Button>(window, "PublishButton").IsEnabled);

        port.Lint = new LintReport(true, []);
        Find<TextBox>(window, "EditorBox").Text = "We are investigating.";
        Click(window, "CheckButton");
        await Task.Yield();
        Pump(window);
        Click(window, "SaveButton");
        await Task.Yield();
        Pump(window);
        Click(window, "PreviewButton");
        await Task.Yield();
        Pump(window);

        Assert.Equal("Core service: degraded", Find<TextBlock>(window, "PreviewText").Text);
        Assert.Contains("Added: Core service: degraded", Texts(window));
        Assert.Contains("Removed: all operational", Texts(window));
        Assert.True(Find<Button>(window, "PublishButton").IsEnabled);
    }

    [AvaloniaFact]
    public async Task The_publish_button_is_absent_without_the_publish_right()
    {
        var port = new Port { Overview = Default(new StatusRights(true, false, false)) };
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);
        pane.Select(pane.Overview!.Drafts[0]);

        var window = Show(StatusIncidentsPaneView.Create(pane));

        Assert.False(Has(window, "PublishButton"));
        Assert.True(Has(window, "SaveButton"));
    }

    [Fact]
    public void The_module_is_optional_registers_two_kinds_and_the_proposed_mnemonics()
    {
        var module = new StatusIncidentsPaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext().With<IStatusIncidentsPort>(new Port()));

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PaneKinds.StatusIncidents, PaneKinds.StatusPublish], registry.Kinds);
        Assert.Equal(["stat", "statp"], StatusIncidentsPaneModule.Commands.Select(c => c.Mnemonic));
        var pane = Assert.IsType<StatusIncidentsPaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.StatusPublish, string.Empty, string.Empty, JsonElement.Parse("{}"))));
        Assert.True(pane.PublishView);
        Assert.Equal(PaneKinds.StatusPublish, pane.Kind);
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
    }

    [Fact]
    public void The_publish_a_status_update_tour_is_data_whose_anchors_are_the_status_mnemonics()
    {
        var tour = StatusTours.PublishAStatusUpdate;

        Assert.Equal("status-incidents.publish-a-status-update", tour.Id);
        Assert.Equal(6, tour.Steps.Count);
        var mnemonics = StatusIncidentsPaneModule.Commands.Select(c => c.Mnemonic).ToHashSet();
        Assert.All(tour.Steps, s => Assert.Contains(s.Anchor!, mnemonics));
    }

    [AvaloniaFact]
    public async Task Secondary_lines_take_the_secondary_text_token_and_follow_a_theme_change()
    {
        const string key = "Bazaar.brush.color.text.secondary";
        var first = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#102030"));
        global::Avalonia.Application.Current!.Resources[key] = first;
        try
        {
            var pane = Pane(new Port { Overview = Default(origin: DraftOrigin.KodoSuggestion) });
            await pane.RefreshAsync(_ct);
            var window = Show(StatusIncidentsPaneView.Create(pane));
            var origin = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "DraftOrigin");
            Assert.Same(first, origin.Foreground);

            var next = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#304050"));
            global::Avalonia.Application.Current.Resources[key] = next;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Same(next, origin.Foreground);
        }
        finally
        {
            global::Avalonia.Application.Current!.Resources.Remove(key);
        }
    }
}

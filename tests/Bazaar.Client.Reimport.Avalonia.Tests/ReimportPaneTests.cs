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

namespace Bazaar.Client.Reimport.Avalonia.Tests;

public sealed class ReimportPaneTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private static readonly Guid _sessionId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class Port : IReimportPort
    {
        public List<ConflictItem> Conflicts { get; set; } = [];

        public ReimportOutcome ListOutcome { get; set; } = ReimportOutcome.Ok;

        public ReimportOutcome DecideOutcome { get; set; } = ReimportOutcome.Ok;

        public List<string> Calls { get; } = [];

        public SessionView View() => new(new SessionInfo(_sessionId, "Trello board", "awaiting_review", 5, Conflicts.Count, Conflicts.Count(c => c.NeedsDecision), DateTimeOffset.UnixEpoch), Conflicts.ToList());

        public ValueTask<ReimportResult<IReadOnlyList<SessionInfo>>> OpenSessionsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(ListOutcome == ReimportOutcome.Ok ? ReimportResult.Ok<IReadOnlyList<SessionInfo>>([View().Session]) : ReimportResult.Of<IReadOnlyList<SessionInfo>>(ListOutcome));

        public ValueTask<ReimportResult<SessionView>> GetAsync(Guid sessionId, CancellationToken cancellationToken) => ValueTask.FromResult(ReimportResult.Ok(View()));

        public ValueTask<ReimportResult<SessionView>> DecideAsync(Guid conflictId, ConflictChoice choice, string? manualValue, string? observedOurs, CancellationToken cancellationToken)
        {
            Calls.Add($"decide {conflictId.ToString("N")[..8]} {choice} {manualValue} seen={observedOurs}");
            if (DecideOutcome == ReimportOutcome.Stale)
            {
                Conflicts = [.. Conflicts.Select(c => c.ConflictId == conflictId ? c with { Ours = "changed again", State = ConflictState.Stale } : c)];
                return ValueTask.FromResult(ReimportResult.Of(ReimportOutcome.Stale, View()));
            }

            if (DecideOutcome != ReimportOutcome.Ok)
            {
                return ValueTask.FromResult(ReimportResult.Of<SessionView>(DecideOutcome));
            }

            Conflicts = [.. Conflicts.Select(c => c.ConflictId == conflictId ? c with { State = ConflictState.Resolved, Choice = choice, ManualValue = manualValue } : c)];
            return ValueTask.FromResult(ReimportResult.Ok(View()));
        }

        public ValueTask<ReimportResult<SessionView>> DecideGroupAsync(Guid sessionId, string groupKey, ConflictChoice choice, IReadOnlyCollection<Guid> reviewedConflictIds, CancellationToken cancellationToken)
        {
            Calls.Add($"group {groupKey} {choice}");
            return ValueTask.FromResult(ReimportResult.Ok(View()));
        }

        public ValueTask<ReimportResult<SessionView>> CommitAsync(Guid sessionId, CancellationToken cancellationToken)
        {
            Calls.Add("commit");
            return ValueTask.FromResult(ReimportResult.Ok(View()));
        }
    }

    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    private static ConflictItem Conflict(int n, string? group = null, string? ours = "ours") =>
        new(Id(n), "kanban_task", "t" + n, "title" + n, "base", ours, "theirs", group, ConflictState.Open);

    private static async Task<ReimportPaneViewModel> Open(Port port)
    {
        var pane = new ReimportPaneViewModel(port);
        await pane.RefreshAsync(_ct);
        await pane.OpenAsync(_sessionId, _ct);
        return pane;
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
        var window = new Window { Width = 1000, Height = 1400, Content = view };
        window.Show();
        Pump(window);
        return window;
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static bool Has(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name);

    private static void Click(Window window, string name)
    {
        Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
    }

    [Fact]
    public async Task Without_a_port_nothing_is_decided()
    {
        var pane = new ReimportPaneViewModel(null);
        await pane.RefreshAsync(_ct);
        await pane.CommitAsync(_ct);

        Assert.Equal(ReimportPaneState.NotConnected, pane.State);
        Assert.False(pane.CanCommit);
    }

    [Fact]
    public async Task Progress_counts_decided_conflicts_and_survives_a_closed_pane()
    {
        var port = new Port { Conflicts = [Conflict(1), Conflict(2), Conflict(3)] };
        var pane = await Open(port);
        await pane.DecideAsync(pane.Pending[0], ConflictChoice.KeepOurs, null, _ct);

        Assert.Equal("1 of 3 conflicts resolved", pane.Current!.Session.Progress);

        pane.Close();
        var reopened = await Open(port);
        Assert.Equal("1 of 3 conflicts resolved", reopened.Current!.Session.Progress);
        Assert.Equal(2, reopened.Pending.Count);
    }

    [Fact]
    public async Task A_decision_carries_the_ours_value_the_person_saw()
    {
        var port = new Port { Conflicts = [Conflict(1, ours: "what I saw")] };
        var pane = await Open(port);

        await pane.DecideAsync(pane.Pending[0], ConflictChoice.TakeTheirs, null, _ct);

        Assert.Equal(["decide 00000001 TakeTheirs  seen=what I saw"], port.Calls);
    }

    [Fact]
    public async Task A_stale_answer_applies_nothing_shows_the_new_ours_and_asks_again()
    {
        var port = new Port { Conflicts = [Conflict(1)], DecideOutcome = ReimportOutcome.Stale };
        var pane = await Open(port);

        await pane.DecideAsync(pane.Pending[0], ConflictChoice.KeepOurs, null, _ct);

        Assert.Equal("changed again", pane.Current!.Conflicts[0].Ours);
        Assert.Equal(ConflictState.Stale, pane.Current.Conflicts[0].State);
        Assert.Single(pane.Pending);
        Assert.False(pane.CanCommit);
        Assert.Contains("decide again", pane.Note);
    }

    [Fact]
    public async Task A_manual_choice_needs_a_typed_value()
    {
        var port = new Port { Conflicts = [Conflict(1)] };
        var pane = await Open(port);

        await pane.DecideAsync(pane.Pending[0], ConflictChoice.ManualValue, null, _ct);

        Assert.Empty(port.Calls);
        await pane.DecideAsync(pane.Pending[0], ConflictChoice.ManualValue, "mine", _ct);
        Assert.Single(port.Calls);
    }

    [Fact]
    public async Task Commit_is_refused_while_any_conflict_needs_a_decision_and_there_is_no_accept_all()
    {
        var port = new Port { Conflicts = [Conflict(1), Conflict(2)] };
        var pane = await Open(port);
        await pane.DecideAsync(pane.Pending[0], ConflictChoice.KeepOurs, null, _ct);

        await pane.CommitAsync(_ct);

        Assert.DoesNotContain("commit", port.Calls);
        Assert.Equal("1 conflict still needs a decision.", pane.Note);
        Assert.DoesNotContain(typeof(ReimportPaneViewModel).GetMethods(), m => m.Name.Contains("All", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_group_confirmation_covers_exactly_the_group_it_names()
    {
        var port = new Port { Conflicts = [Conflict(1, "g"), Conflict(2, "g"), Conflict(3, "other"), Conflict(4)] };
        var pane = await Open(port);
        var confirmation = new GroupConfirmation("g", new HashSet<Guid> { Id(1), Id(2) });

        await pane.DecideGroupAsync(confirmation, ConflictChoice.TakeTheirs, _ct);

        Assert.Equal(2, port.Calls.Count);
        Assert.Equal([Id(3), Id(4)], pane.Pending.Select(c => c.ConflictId));
    }

    [Fact]
    public async Task A_group_confirmation_that_no_longer_matches_is_refused_and_a_typed_value_is_never_a_group_choice()
    {
        var port = new Port { Conflicts = [Conflict(1, "g"), Conflict(2, "g"), Conflict(3, "g")] };
        var pane = await Open(port);

        await pane.DecideGroupAsync(new GroupConfirmation("g", new HashSet<Guid> { Id(1), Id(2) }), ConflictChoice.KeepOurs, _ct);
        await pane.DecideGroupAsync(new GroupConfirmation("g", new HashSet<Guid> { Id(1), Id(2), Id(3) }), ConflictChoice.ManualValue, _ct);

        Assert.Empty(port.Calls);
        Assert.Equal(3, pane.Pending.Count);
    }

    [Fact]
    public async Task A_group_stops_at_the_first_stale_field()
    {
        var port = new Port { Conflicts = [Conflict(1, "g"), Conflict(2, "g")], DecideOutcome = ReimportOutcome.Stale };
        var pane = await Open(port);

        await pane.DecideGroupAsync(new GroupConfirmation("g", new HashSet<Guid> { Id(1), Id(2) }), ConflictChoice.KeepOurs, _ct);

        Assert.Single(port.Calls);
        Assert.StartsWith("Stopped at", pane.Note);
    }

    [AvaloniaFact]
    public async Task A_conflict_shows_three_values_and_a_decided_field_shows_one()
    {
        var port = new Port { Conflicts = [Conflict(1), Conflict(2)] };
        var pane = await Open(port);
        await pane.DecideAsync(pane.Pending[1], ConflictChoice.KeepOurs, null, _ct);

        var window = Show(ReimportPaneView.Create(pane));

        Assert.Equal(3, Find<Grid>(window, $"DiffCells_{Id(1):N}").Children.Count);
        Assert.Single(Find<Grid>(window, $"DiffCells_{Id(2):N}").Children);
        Assert.Contains("Decided: kept ours", window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Equal("kanban_task t1: title1, base base, theirs theirs, ours ours", AutomationProperties.GetName(Find<Border>(window, $"DiffRow_{Id(1):N}")));
        Assert.False(Find<Button>(window, "CommitButton").IsEnabled);
    }

    [AvaloniaFact]
    public async Task Pressing_take_theirs_decides_that_one_field_only()
    {
        var port = new Port { Conflicts = [Conflict(1), Conflict(2)] };
        var pane = await Open(port);
        var window = Show(ReimportPaneView.Create(pane));

        Click(window, $"Theirs_{Id(1):N}");
        await Task.Yield();
        Pump(window);

        Assert.Single(port.Calls);
        Assert.Single(pane.Pending);
    }

    [AvaloniaFact]
    public async Task A_stale_conflict_is_marked_in_words()
    {
        var port = new Port { Conflicts = [Conflict(1)], DecideOutcome = ReimportOutcome.Stale };
        var pane = await Open(port);
        await pane.DecideAsync(pane.Pending[0], ConflictChoice.KeepOurs, null, _ct);

        var window = Show(ReimportPaneView.Create(pane));

        Assert.Equal("Stale: ours changed since the diff", Find<TextBlock>(window, "DiffMarker").Text);
    }

    [AvaloniaFact]
    public async Task A_group_shows_its_fields_and_one_confirmation_pair()
    {
        var port = new Port { Conflicts = [Conflict(1, "g"), Conflict(2, "g")] };
        var pane = await Open(port);
        var window = Show(ReimportPaneView.Create(pane));

        Assert.True(Has(window, "Group_g"));
        Assert.True(Has(window, "GroupTheirs_g"));

        Click(window, "GroupOurs_g");
        await Task.Yield();
        Pump(window);

        Assert.Equal(2, port.Calls.Count);
        Assert.True(Find<Button>(window, "CommitButton").IsEnabled);
    }

    [AvaloniaFact]
    public async Task The_session_list_resumes_a_session_and_a_denied_list_is_an_error()
    {
        var port = new Port { Conflicts = [Conflict(1)] };
        var pane = new ReimportPaneViewModel(port);
        var window = Show(ReimportPaneView.Create(pane));
        await Task.Yield();
        Pump(window);

        Click(window, $"Open_{_sessionId:N}");
        await Task.Yield();
        Pump(window);
        Assert.True(Has(window, "SessionView"));

        var denied = new ReimportPaneViewModel(new Port { ListOutcome = ReimportOutcome.Denied });
        await denied.RefreshAsync(_ct);
        Assert.Equal("The server did not let you review re-imports.", denied.StatusText);
    }

    [Fact]
    public void The_module_is_optional_and_registers_the_pane_and_the_reim_mnemonic()
    {
        var module = new ReimportPaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext().With<IReimportPort>(new Port()));

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PaneKinds.Reimport], registry.Kinds);
        Assert.Equal(["reim"], ReimportPaneModule.Commands.Select(c => c.Mnemonic));
        var pane = Assert.IsType<ReimportPaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.Reimport, string.Empty, string.Empty, JsonElement.Parse("{}"))));
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
    }

    [AvaloniaFact]
    public async Task Conflict_rows_are_raised_cards_and_commit_is_the_primary_action()
    {
        const string key = "Bazaar.brush.color.surface.raised";
        var first = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#102030"));
        global::Avalonia.Application.Current!.Resources[key] = first;
        try
        {
            var pane = await Open(new Port { Conflicts = [Conflict(1)] });
            var window = Show(ReimportPaneView.Create(pane));
            var row = Find<Border>(window, $"DiffRow_{Id(1):N}");
            Assert.Same(first, row.Background);

            var next = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.Parse("#304050"));
            global::Avalonia.Application.Current.Resources[key] = next;
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Same(next, row.Background);
            Assert.Contains("primary", Find<Button>(window, "CommitButton").Classes);
        }
        finally
        {
            global::Avalonia.Application.Current!.Resources.Remove(key);
        }
    }
}

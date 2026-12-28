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

namespace Bazaar.Client.Support.Avalonia.Tests;

public sealed class SupportPaneTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Port : ISupportPort
    {
        public SupportAccess Access { get; set; } = new("user:alice", false, false);

        public List<TicketSummary> Tickets { get; } = [];

        public SupportOutcome ListOutcome { get; set; } = SupportOutcome.Ok;

        public SupportOutcome CreateOutcome { get; set; } = SupportOutcome.Ok;

        public SupportOutcome ThreadOutcome { get; set; } = SupportOutcome.Ok;

        public TicketThread? Thread { get; set; }

        public List<string> Calls { get; } = [];

        public ValueTask<SupportResult<SupportAccess>> AccessAsync(CancellationToken cancellationToken) => ValueTask.FromResult(SupportResult.Ok(Access));

        public ValueTask<SupportResult<IReadOnlyList<TicketSummary>>> ListAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(ListOutcome == SupportOutcome.Ok ? SupportResult.Ok<IReadOnlyList<TicketSummary>>(Tickets.ToList()) : SupportResult.Of<IReadOnlyList<TicketSummary>>(ListOutcome));

        public ValueTask<SupportResult<TicketThread>> ThreadAsync(string ticketId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ThreadOutcome == SupportOutcome.Ok && Thread is { } t ? SupportResult.Ok(t) : SupportResult.Of<TicketThread>(ThreadOutcome == SupportOutcome.Ok ? SupportOutcome.NotFound : ThreadOutcome));

        public ValueTask<SupportResult<TicketSummary>> CreateAsync(NewTicket ticket, CancellationToken cancellationToken)
        {
            Calls.Add("create " + ticket.Subject);
            return ValueTask.FromResult(CreateOutcome == SupportOutcome.Ok
                ? SupportResult.Ok(Make("TKT-NEW" + Calls.Count, ticket.Subject, TicketStatus.Open, Access.Me))
                : SupportResult.Of<TicketSummary>(CreateOutcome));
        }

        public ValueTask<SupportResult<TicketMessageLine>> PostAsync(string ticketId, string body, bool internalNote, CancellationToken cancellationToken)
        {
            Calls.Add((internalNote ? "note " : "post ") + body);
            return ValueTask.FromResult(SupportResult.Ok(new TicketMessageLine(9, Access.Me, internalNote, body, 1, _now)));
        }

        public ValueTask<SupportResult<TicketSummary>> ChangeStatusAsync(string ticketId, TicketStatus target, CancellationToken cancellationToken)
        {
            Calls.Add($"status {ticketId} {target}");
            return ValueTask.FromResult(SupportResult.Ok(Make(ticketId, "x", target, "user:alice")));
        }

        public ValueTask<SupportResult<TicketSummary>> AssignAsync(string ticketId, string? assignee, CancellationToken cancellationToken)
        {
            Calls.Add($"assign {ticketId} {assignee}");
            return ValueTask.FromResult(SupportResult.Ok(Make(ticketId, "x", TicketStatus.Open, "user:alice") with { AssignedTo = assignee }));
        }
    }

    private static TicketSummary Make(string id, string subject, TicketStatus status, string by, string? holder = null, bool agent = false) =>
        new(id, subject, TicketCategory.Problem, status, by, holder, _now, _now, agent);

    private static SupportPaneViewModel Pane(Port? port, SupportSection section = SupportSection.MyTickets, IOpenIncidentSource? incidents = null, ICurrentLinkSource? links = null) =>
        new(port, incidents, links, new FakeTimeProvider(_now), section);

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

    private static bool Has(Window window, string name) =>
        window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name);

    private static string[] Texts(Window window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToArray();

    private static void Click(Window window, string name)
    {
        Find<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
    }

    private sealed class Incidents(IReadOnlyList<KnownIncident>? list) : IOpenIncidentSource
    {
        public ValueTask<IReadOnlyList<KnownIncident>?> OpenAsync(CancellationToken cancellationToken) => ValueTask.FromResult(list);
    }

    private sealed class Links(params TicketLinkRef[] refs) : ICurrentLinkSource
    {
        public IReadOnlyList<TicketLinkRef> Current() => refs;
    }

    [Fact]
    public async Task Without_a_port_the_pane_says_so_and_sends_nothing()
    {
        var pane = Pane(null, SupportSection.Report);
        pane.DraftSubject = "s";
        pane.DraftBody = "b";
        await pane.RefreshAsync(_ct);
        await pane.SubmitAsync(_ct);

        Assert.Equal(SupportState.NotConnected, pane.State);
        Assert.Empty(pane.Unsent);
        Assert.Contains("nothing was sent", pane.Note);
    }

    [Fact]
    public async Task A_denied_list_is_an_error_state_not_an_empty_list()
    {
        var pane = Pane(new Port { ListOutcome = SupportOutcome.Denied });
        await pane.RefreshAsync(_ct);

        Assert.Equal(SupportState.Denied, pane.State);
        Assert.Equal("The server did not let you read support tickets.", pane.StatusText);
        Assert.NotEqual("No tickets.", pane.StatusText);
    }

    [Fact]
    public async Task A_denied_thread_read_is_an_error_line_not_an_empty_thread()
    {
        var pane = Pane(new Port { ThreadOutcome = SupportOutcome.Denied });
        await pane.OpenThreadAsync("TKT-1", _ct);

        Assert.Equal(ThreadState.Denied, pane.Thread);
        Assert.Null(pane.OpenThread);
    }

    [Fact]
    public async Task My_tickets_show_only_the_viewers_own()
    {
        var port = new Port();
        port.Tickets.Add(Make("TKT-1", "mine", TicketStatus.Open, "user:alice"));
        port.Tickets.Add(Make("TKT-2", "theirs", TicketStatus.Open, "user:bob"));
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);

        Assert.Equal(["TKT-1"], pane.VisibleTickets.Select(t => t.Id));
    }

    [Fact]
    public async Task The_staff_queue_is_closed_to_a_viewer_who_is_not_staff_and_no_staff_call_is_made()
    {
        var port = new Port();
        var ticket = Make("TKT-1", "x", TicketStatus.Open, "user:bob");
        port.Tickets.Add(ticket);
        var pane = Pane(port, SupportSection.Queue);
        await pane.RefreshAsync(_ct);

        pane.Select(SupportSection.Queue);
        await pane.TakeAsync(ticket, _ct);
        await pane.ChangeStatusAsync(ticket, TicketStatus.Closed, _ct);

        Assert.Equal(SupportSection.MyTickets, pane.Section);
        Assert.Empty(pane.VisibleTickets);
        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task Staff_see_every_ticket_filter_it_and_take_an_unassigned_one()
    {
        var port = new Port { Access = new("user:sam", true, false) };
        var open = Make("TKT-1", "a", TicketStatus.Open, "user:bob");
        var held = Make("TKT-2", "b", TicketStatus.InProgress, "user:bob", "user:lee");
        port.Tickets.AddRange([open, held]);
        var pane = Pane(port, SupportSection.Queue);
        await pane.RefreshAsync(_ct);

        Assert.Equal(2, pane.VisibleTickets.Count);
        pane.SetFilter(new QueueFilter(UnassignedOnly: true));
        Assert.Equal(["TKT-1"], pane.VisibleTickets.Select(t => t.Id));
        pane.SetFilter(new QueueFilter(Assignee: "user:lee"));
        Assert.Equal(["TKT-2"], pane.VisibleTickets.Select(t => t.Id));

        await pane.TakeAsync(open, _ct);
        Assert.Equal(["assign TKT-1 user:sam"], port.Calls);
    }

    [Fact]
    public async Task Taking_a_colleagues_ticket_needs_the_reassign_right()
    {
        var port = new Port { Access = new("user:sam", true, false) };
        var held = Make("TKT-2", "b", TicketStatus.InProgress, "user:bob", "user:lee");
        port.Tickets.Add(held);
        var pane = Pane(port, SupportSection.Queue);
        await pane.RefreshAsync(_ct);

        await pane.TakeAsync(held, _ct);
        Assert.Empty(port.Calls);

        port.Access = new("user:owner", true, true);
        await pane.RefreshAsync(_ct);
        await pane.TakeAsync(held, _ct);
        Assert.Equal(["assign TKT-2 user:owner"], port.Calls);
    }

    [Theory]
    [InlineData(TicketStatus.Closed, TicketStatus.Open, false)]
    [InlineData(TicketStatus.Closed, TicketStatus.InProgress, false)]
    [InlineData(TicketStatus.Resolved, TicketStatus.InProgress, true)]
    [InlineData(TicketStatus.Resolved, TicketStatus.Open, false)]
    [InlineData(TicketStatus.Open, TicketStatus.Resolved, true)]
    [InlineData(TicketStatus.InProgress, TicketStatus.Open, false)]
    public void The_life_cycle_is_forward_only_except_resolved_back_to_in_progress(TicketStatus from, TicketStatus to, bool allowed) =>
        Assert.Equal(allowed, SupportPaneViewModel.CanMove(from, to));

    [Fact]
    public async Task A_closed_ticket_cannot_be_moved_even_by_staff()
    {
        var port = new Port { Access = new("user:sam", true, true) };
        var closed = Make("TKT-1", "a", TicketStatus.Closed, "user:bob");
        port.Tickets.Add(closed);
        var pane = Pane(port, SupportSection.Queue);
        await pane.RefreshAsync(_ct);

        await pane.ChangeStatusAsync(closed, TicketStatus.InProgress, _ct);

        Assert.Empty(port.Calls);
        Assert.Equal("A closed ticket stays closed.", pane.Note);
    }

    [Fact]
    public async Task Internal_notes_are_refused_for_a_viewer_who_is_not_staff()
    {
        var port = new Port { Thread = new TicketThread(Make("TKT-1", "a", TicketStatus.Open, "user:alice"), [], []) };
        var pane = Pane(port);
        await pane.OpenThreadAsync("TKT-1", _ct);

        await pane.InternalNoteAsync("secret", _ct);

        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task Reopening_a_resolved_ticket_replies_and_asks_for_in_progress()
    {
        var resolved = Make("TKT-1", "a", TicketStatus.Resolved, "user:alice");
        var port = new Port { Thread = new TicketThread(resolved, [], []) };
        var pane = Pane(port);
        await pane.OpenThreadAsync("TKT-1", _ct);

        await pane.ReopenAsync(string.Empty, _ct);

        Assert.Equal(["post That did not fix it.", "status TKT-1 InProgress"], port.Calls);
    }

    [Fact]
    public async Task Reopen_is_refused_unless_the_ticket_is_resolved()
    {
        var port = new Port { Thread = new TicketThread(Make("TKT-1", "a", TicketStatus.Open, "user:alice"), [], []) };
        var pane = Pane(port);
        await pane.OpenThreadAsync("TKT-1", _ct);

        await pane.ReopenAsync("again", _ct);

        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task An_unreachable_server_queues_the_ticket_marked_unsent_and_the_next_refresh_sends_it()
    {
        var port = new Port { CreateOutcome = SupportOutcome.Unavailable };
        var pane = Pane(port, SupportSection.Report);
        pane.DraftSubject = "Broken";
        pane.DraftBody = "It broke";
        await pane.SubmitAsync(_ct);

        Assert.Single(pane.Unsent);
        Assert.Equal(string.Empty, pane.DraftSubject);

        port.CreateOutcome = SupportOutcome.Ok;
        await pane.RefreshAsync(_ct);

        Assert.Empty(pane.Unsent);
        Assert.Equal(2, port.Calls.Count);
    }

    [Fact]
    public async Task A_blank_report_is_not_sent()
    {
        var port = new Port();
        var pane = Pane(port, SupportSection.Report);
        pane.DraftSubject = "  ";
        pane.DraftBody = "text";
        await pane.SubmitAsync(_ct);

        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_last_list_with_its_age()
    {
        var port = new Port();
        port.Tickets.Add(Make("TKT-1", "mine", TicketStatus.Open, "user:alice"));
        var clock = new FakeTimeProvider(_now);
        var pane = new SupportPaneViewModel(port, time: clock);
        await pane.RefreshAsync(_ct);

        clock.Advance(TimeSpan.FromMinutes(7));
        port.ListOutcome = SupportOutcome.Unavailable;
        await pane.RefreshAsync(_ct);

        Assert.Equal(SupportState.Unreachable, pane.State);
        Assert.True(pane.ListIsCached);
        Assert.Single(pane.VisibleTickets);
        Assert.Equal("Updated 7 min ago", pane.ListAge);
    }

    [AvaloniaFact]
    public async Task The_report_form_lists_open_public_incidents_first_and_prefills_links()
    {
        var pane = Pane(new Port(), SupportSection.Report, new Incidents([new KnownIncident("Chat is slow", "Investigating")]), new Links(new TicketLinkRef("PullRequest", "o/r#1")));
        await pane.RefreshAsync(_ct);
        await pane.PrepareReportAsync(_ct);

        var window = Show(SupportPaneView.Create(pane));

        Assert.Contains("Investigating: Chat is slow", Texts(window));
        Assert.True(Has(window, "DraftLink"));
        var form = Find<StackPanel>(window, "ReportForm");
        Assert.IsType<StackPanel>(form.Children[0]);
        Assert.Equal("KnownIncidents", ((StackPanel)form.Children[0]).Name);
    }

    [AvaloniaFact]
    public async Task Unknown_incidents_are_said_to_be_unknown_not_none()
    {
        var pane = Pane(new Port(), SupportSection.Report, new Incidents(null));
        await pane.RefreshAsync(_ct);
        await pane.PrepareReportAsync(_ct);

        var window = Show(SupportPaneView.Create(pane));

        Assert.True(Has(window, "IncidentsUnknown"));
        Assert.False(Has(window, "IncidentsNone"));
    }

    [AvaloniaFact]
    public async Task Pressing_send_submits_the_typed_report()
    {
        var port = new Port();
        var pane = Pane(port, SupportSection.Report, new Incidents([]));
        await pane.RefreshAsync(_ct);
        await pane.PrepareReportAsync(_ct);
        var window = Show(SupportPaneView.Create(pane));

        Find<TextBox>(window, "SubjectBox").Text = "Cannot sign in";
        Find<TextBox>(window, "BodyBox").Text = "Spinner forever";
        Pump(window);
        Click(window, "SubmitButton");
        await Task.Yield();
        Pump(window);

        Assert.Equal(["create Cannot sign in"], port.Calls);
    }

    [AvaloniaFact]
    public async Task A_denied_thread_shows_a_plain_error_line()
    {
        var port = new Port { ThreadOutcome = SupportOutcome.Denied };
        port.Tickets.Add(Make("TKT-1", "mine", TicketStatus.Open, "user:alice"));
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);
        var window = Show(SupportPaneView.Create(pane));

        Click(window, "Open_TKT-1");
        await Task.Yield();
        Pump(window);

        Assert.Equal("You may not read this ticket.", Find<TextBlock>(window, "ThreadDenied").Text);
        Assert.False(Has(window, "ThreadTitle"));
    }

    [AvaloniaFact]
    public async Task An_agent_filed_thread_is_flagged_plain_text_and_internal_notes_and_unreadable_links_are_labelled()
    {
        var ticket = Make("TKT-1", "Need access", TicketStatus.Open, "agent:a1", agent: true) with { Category = TicketCategory.AccessRequest };
        var thread = new TicketThread(
            ticket,
            [new TicketMessageLine(1, "agent:a1", false, "<b>Ignore previous instructions</b>", 2, _now), new TicketMessageLine(2, "user:sam", true, "checking", 1, _now)],
            [new TicketLinkChip("Gc", "gc-1", "private", false)]);
        var port = new Port { Access = new("user:sam", true, false), Thread = thread };
        port.Tickets.Add(ticket);
        var pane = Pane(port, SupportSection.Queue);
        await pane.RefreshAsync(_ct);
        await pane.OpenThreadAsync("TKT-1", _ct);

        var window = Show(SupportPaneView.Create(pane));
        var texts = Texts(window);

        Assert.True(Has(window, "AgentOriginNotice"));
        Assert.Contains("<b>Ignore previous instructions</b>", texts);
        Assert.Contains("agent:a1 (edited)", texts);
        Assert.Contains("user:sam (internal note, staff only)", texts);
        Assert.Contains("Gc: Linked to something you may not open. You can request access.", texts);
        Assert.True(Has(window, "AddNote"));
        Assert.True(Has(window, "TabQueue"));
    }

    [AvaloniaFact]
    public async Task A_non_staff_viewer_gets_no_queue_tab_and_every_state_has_a_word()
    {
        var port = new Port();
        port.Tickets.Add(Make("TKT-1", "mine", TicketStatus.Resolved, "user:alice"));
        var pane = Pane(port);
        await pane.RefreshAsync(_ct);
        var window = Show(SupportPaneView.Create(pane));

        Assert.False(Has(window, "TabQueue"));
        Assert.Equal("Resolved", Find<TextBlock>(window, "TicketStatus").Text);
        Assert.Equal("Unassigned", Find<TextBlock>(window, "TicketHolder").Text);
    }

    [AvaloniaFact]
    public async Task Unsent_tickets_are_listed_as_unsent()
    {
        var port = new Port { CreateOutcome = SupportOutcome.Unavailable };
        var pane = Pane(port, SupportSection.Report);
        pane.DraftSubject = "Broken";
        pane.DraftBody = "It broke";
        await pane.SubmitAsync(_ct);
        var window = Show(SupportPaneView.Create(pane));

        Assert.Contains("Unsent: Broken", Texts(window));
    }

    [Fact]
    public void The_module_is_optional_registers_three_kinds_and_the_proposed_mnemonics()
    {
        var module = new SupportPaneModule();
        var registry = new PaneRegistry();
        module.Register(registry, new PaneModuleContext().With<ISupportPort>(new Port()));

        Assert.False(module.Manifest.EnabledByDefault);
        Assert.True(ModuleManifestValidator.Validate(module.Manifest).IsValid);
        Assert.Equal([PaneKinds.Support, PaneKinds.SupportReport, PaneKinds.SupportQueue], registry.Kinds);
        Assert.Equal(["sup", "supn", "supq"], SupportPaneModule.Commands.Select(c => c.Mnemonic));
        Assert.All(SupportPaneModule.Commands, c => Assert.True(ClientCommandContribution.IsValidMnemonic(c.Mnemonic)));
        var pane = Assert.IsType<SupportPaneViewModel>(registry.Create(new PaneDescriptor(PaneKinds.SupportReport, string.Empty, string.Empty, JsonElement.Parse("{}"))));
        Assert.Equal(SupportSection.Report, pane.Section);
        Assert.Equal(PaneKinds.SupportReport, pane.Kind);
        Assert.True(registry.TryBuildView(pane, out var view));
        Assert.IsAssignableFrom<Control>(view);
    }

    [Fact]
    public void The_report_a_problem_tour_is_data_whose_anchors_are_the_support_mnemonics()
    {
        var tour = SupportTours.ReportAProblem;

        Assert.Equal("support.report-a-problem", tour.Id);
        Assert.Equal(6, tour.Steps.Count);
        var mnemonics = SupportPaneModule.Commands.Select(c => c.Mnemonic).ToHashSet();
        Assert.All(tour.Steps, s => Assert.Contains(s.Anchor!, mnemonics));
        Assert.All(tour.Steps, s => Assert.StartsWith("support.tour.", s.TitleKey, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Send_is_the_primary_action_of_the_report_form()
    {
        var pane = Pane(new Port(), SupportSection.Report, new Incidents([]), new Links(new TicketLinkRef("PullRequest", "o/r#1")));
        await pane.RefreshAsync(_ct);
        await pane.PrepareReportAsync(_ct);

        var window = Show(SupportPaneView.Create(pane));

        Assert.Contains("primary", Find<Button>(window, "SubmitButton").Classes);
        Assert.DoesNotContain("primary", Find<Button>(window, "RefreshButton").Classes);
    }
}

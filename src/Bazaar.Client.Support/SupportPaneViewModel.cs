using Bazaar.Client.Abstractions.Panes;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Support;

/// <summary>What the pane shows instead of, or above, its lists.</summary>
public enum SupportState
{
    /// <summary>Nothing has been read yet.</summary>
    NotLoaded,

    /// <summary>The list is showing.</summary>
    Available,

    /// <summary>The head supplied no support port. The pane says so and sends nothing.</summary>
    NotConnected,

    /// <summary>The server refused this viewer. Shown as an error, never as an empty list.</summary>
    Denied,

    /// <summary>The server could not be reached. A cached list, if any, stays on screen with its age.</summary>
    Unreachable,
}

/// <summary>What the open thread shows.</summary>
public enum ThreadState
{
    None,
    Loaded,

    /// <summary>The viewer may not read the thread. An empty list would disclose that the ticket exists, so this is an error line (doc 77 section 9.2).</summary>
    Denied,
    NotFound,
    Unreachable,
}

/// <summary>
/// The Support pane (docs/design/77 section 11.1): report a problem, my tickets and the staff queue. The server decides who may read and
/// act; this model asks, refuses locally what the rules already forbid (a closed ticket, staff actions for a non-staff viewer) and shows
/// every state in words. Text typed by an agent is held as plain text and flagged. Call on the UI thread.
/// </summary>
public sealed class SupportPaneViewModel : IPaneViewModel
{
    private readonly ISupportPort? _port;
    private readonly IOpenIncidentSource? _incidents;
    private readonly ICurrentLinkSource? _links;
    private readonly TimeProvider _time;
    private readonly List<TicketSummary> _tickets = [];
    private readonly List<UnsentTicket> _unsent = [];
    private readonly List<TicketLinkRef> _draftLinks = [];

    public SupportPaneViewModel(
        ISupportPort? port,
        IOpenIncidentSource? incidents = null,
        ICurrentLinkSource? links = null,
        TimeProvider? time = null,
        SupportSection section = SupportSection.MyTickets,
        string? title = null)
    {
        _port = port;
        _incidents = incidents;
        _links = links;
        _time = time ?? TimeProvider.System;
        Section = section;
        OpeningSection = section;
        Title = title ?? "Support";
        State = port is null ? SupportState.NotConnected : SupportState.NotLoaded;
    }

    /// <summary>The pane kind that matches the opening section.</summary>
    public string Kind => OpeningSection switch
    {
        SupportSection.Report => PaneKinds.SupportReport,
        SupportSection.Queue => PaneKinds.SupportQueue,
        _ => PaneKinds.Support,
    };

    public string Title { get; }

    /// <summary>Raised after anything the view shows changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The section the pane was opened on (the command that opened it decides).</summary>
    public SupportSection OpeningSection { get; }

    public SupportSection Section { get; private set; }

    public SupportState State { get; private set; }

    /// <summary>The viewer's rights, or null until read. Staff views stay shut until this says otherwise.</summary>
    public SupportAccess? Access { get; private set; }

    public bool IsStaff => Access is { IsStaff: true };

    public QueueFilter Filter { get; private set; } = new();

    /// <summary>When the list was last read from the server, or null.</summary>
    public DateTimeOffset? ListedAt { get; private set; }

    /// <summary>True when the last refresh failed and the list on screen is the earlier one.</summary>
    public bool ListIsCached { get; private set; }

    public ThreadState Thread { get; private set; }

    public TicketThread? OpenThread { get; private set; }

    /// <summary>The result of the last action in words, or empty.</summary>
    public string Note { get; private set; } = string.Empty;

    public string DraftSubject { get; set; } = string.Empty;

    public string DraftBody { get; set; } = string.Empty;

    public TicketCategory DraftCategory { get; set; } = TicketCategory.Problem;

    public IReadOnlyList<TicketLinkRef> DraftLinks => _draftLinks;

    /// <summary>Open public incidents from the status module. Null means unknown, shown as such, never as "none".</summary>
    public IReadOnlyList<KnownIncident>? KnownIncidents { get; private set; }

    /// <summary>Tickets waiting on this device for the server to come back, each marked unsent.</summary>
    public IReadOnlyList<UnsentTicket> Unsent => _unsent;

    /// <summary>The tickets for the current section: the viewer's own, or the filtered queue.</summary>
    public IReadOnlyList<TicketSummary> VisibleTickets => (Section, Access) switch
    {
        (SupportSection.Queue, { IsStaff: true }) => _tickets.Where(Filter.Matches).OrderBy(t => t.UpdatedAt).ToList(),
        (SupportSection.Queue, _) => [],
        (_, { } a) => _tickets.Where(t => string.Equals(t.CreatedBy, a.Me, StringComparison.Ordinal)).OrderByDescending(t => t.UpdatedAt).ToList(),
        _ => _tickets.OrderByDescending(t => t.UpdatedAt).ToList(),
    };

    /// <summary>The line above the list.</summary>
    public string StatusText => State switch
    {
        SupportState.NotLoaded => "Loading tickets",
        SupportState.NotConnected => "Support is not connected to this client.",
        SupportState.Denied => "The server did not let you read support tickets.",
        SupportState.Unreachable => _tickets.Count > 0 ? "The server could not be reached. Showing the last list." : "The server could not be reached. Try again.",
        _ => VisibleTickets.Count == 0 ? "No tickets." : $"{VisibleTickets.Count} ticket{(VisibleTickets.Count == 1 ? string.Empty : "s")}",
    };

    /// <summary>How old the cached list is, in words, or empty when it was never read.</summary>
    public string ListAge
    {
        get
        {
            if (ListedAt is not { } at)
            {
                return string.Empty;
            }

            var span = _time.GetUtcNow() - at;
            var text = span.TotalMinutes < 1 ? "just now"
                : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
                : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago"
                : $"{(int)span.TotalDays} d ago";
            return $"Updated {text}";
        }
    }

    /// <summary>Switches the section. The staff queue is refused for a viewer who is not staff.</summary>
    public void Select(SupportSection section)
    {
        if (section == SupportSection.Queue && !IsStaff)
        {
            Note = "The staff queue is for support staff.";
            Raise();
            return;
        }

        Section = section;
        Raise();
    }

    /// <summary>Reads who the viewer is and the ticket list, then sends any unsent tickets. Never throws for a server problem.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null)
        {
            State = SupportState.NotConnected;
            Raise();
            return;
        }

        var access = await _port.AccessAsync(cancellationToken).ConfigureAwait(true);
        if (access.IsOk)
        {
            Access = access.Value;
        }

        var list = await _port.ListAsync(cancellationToken).ConfigureAwait(true);
        switch (list.Outcome)
        {
            case SupportOutcome.Ok when list.Value is { } items:
                _tickets.Clear();
                _tickets.AddRange(items);
                ListedAt = _time.GetUtcNow();
                ListIsCached = false;
                State = SupportState.Available;
                break;
            case SupportOutcome.Denied:
                _tickets.Clear();
                State = SupportState.Denied;
                break;
            default:
                ListIsCached = _tickets.Count > 0;
                State = SupportState.Unreachable;
                break;
        }

        if (Section == SupportSection.Queue && !IsStaff)
        {
            Section = SupportSection.MyTickets;
        }

        Raise();
        if (State == SupportState.Available)
        {
            await FlushUnsentAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Sets the staff queue filter.</summary>
    public void SetFilter(QueueFilter filter)
    {
        Filter = filter ?? throw new ArgumentNullException(nameof(filter));
        Raise();
    }

    /// <summary>Opens a thread. A denied read becomes <see cref="ThreadState.Denied"/>, an error line, never an empty list.</summary>
    public async Task OpenThreadAsync(string ticketId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ticketId);
        if (_port is null)
        {
            return;
        }

        var result = await _port.ThreadAsync(ticketId, cancellationToken).ConfigureAwait(true);
        (Thread, OpenThread) = result.Outcome switch
        {
            SupportOutcome.Ok when result.Value is { } thread => (ThreadState.Loaded, thread),
            SupportOutcome.Denied => (ThreadState.Denied, (TicketThread?)null),
            SupportOutcome.NotFound => (ThreadState.NotFound, null),
            _ => (ThreadState.Unreachable, null),
        };
        Raise();
    }

    /// <summary>Loads what the report form shows first: the open public incidents and the links the pane can prefill.</summary>
    public async Task PrepareReportAsync(CancellationToken cancellationToken = default)
    {
        KnownIncidents = _incidents is null ? null : await _incidents.OpenAsync(cancellationToken).ConfigureAwait(true);
        if (_links is not null && _draftLinks.Count == 0)
        {
            _draftLinks.AddRange(_links.Current());
        }

        Raise();
    }

    /// <summary>Drops one prefilled link from the draft.</summary>
    public void RemoveDraftLink(TicketLinkRef link)
    {
        _draftLinks.Remove(link);
        Raise();
    }

    /// <summary>
    /// Sends the draft. A blank subject or body is refused. If the server cannot be reached the ticket is kept on this device, marked
    /// unsent, and goes out on the next successful refresh. With no support port nothing is queued: there is nowhere to send it.
    /// </summary>
    public async Task SubmitAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(DraftSubject) || string.IsNullOrWhiteSpace(DraftBody))
        {
            Note = "Add a subject and say what happened before sending.";
            Raise();
            return;
        }

        if (_port is null)
        {
            Note = "Support is not connected to this client, so nothing was sent.";
            Raise();
            return;
        }

        var ticket = new NewTicket(DraftCategory, DraftSubject.Trim(), DraftBody.Trim(), _draftLinks.ToList());
        var result = await _port.CreateAsync(ticket, cancellationToken).ConfigureAwait(true);
        switch (result.Outcome)
        {
            case SupportOutcome.Ok when result.Value is { } created:
                _tickets.Add(created);
                ClearDraft();
                Note = $"Sent. Your ticket is {created.Id}.";
                break;
            case SupportOutcome.Unavailable:
                _unsent.Add(new UnsentTicket(Guid.NewGuid(), ticket, _time.GetUtcNow()));
                ClearDraft();
                Note = "The server could not be reached. The ticket is saved on this device, marked unsent, and will go out when it can.";
                break;
            case SupportOutcome.Denied:
                Note = "The server did not let you open a ticket.";
                break;
            default:
                Note = "The server refused the ticket.";
                break;
        }

        Raise();
    }

    /// <summary>Sends every unsent ticket in the order it was written. One that fails stays queued.</summary>
    public async Task FlushUnsentAsync(CancellationToken cancellationToken = default)
    {
        if (_port is null)
        {
            return;
        }

        foreach (var held in _unsent.ToList())
        {
            var result = await _port.CreateAsync(held.Ticket, cancellationToken).ConfigureAwait(true);
            if (result.IsOk)
            {
                _unsent.Remove(held);
                _tickets.Add(result.Value!);
                Note = $"Sent a ticket that had been waiting: {result.Value!.Id}.";
            }
            else if (result.Outcome == SupportOutcome.Unavailable)
            {
                break;
            }
        }

        Raise();
    }

    /// <summary>Adds a public reply to the open thread.</summary>
    public Task ReplyAsync(string body, CancellationToken cancellationToken = default) => PostAsync(body, internalNote: false, cancellationToken);

    /// <summary>Adds a staff-only note to the open thread. Refused for a viewer who is not staff.</summary>
    public Task InternalNoteAsync(string body, CancellationToken cancellationToken = default)
    {
        if (!IsStaff)
        {
            Note = "Only support staff may add internal notes.";
            Raise();
            return Task.CompletedTask;
        }

        return PostAsync(body, internalNote: true, cancellationToken);
    }

    /// <summary>Replies "that did not fix it" on a resolved ticket and asks for it to go back to in progress (doc 77 section 9.1).</summary>
    public async Task ReopenAsync(string body, CancellationToken cancellationToken = default)
    {
        if (_port is null || OpenThread is not { } open || open.Ticket.Status != TicketStatus.Resolved)
        {
            Note = "Only a resolved ticket can be reopened.";
            Raise();
            return;
        }

        await PostAsync(string.IsNullOrWhiteSpace(body) ? "That did not fix it." : body, internalNote: false, cancellationToken).ConfigureAwait(true);
        await OpenThreadAsync(open.Ticket.Id, cancellationToken).ConfigureAwait(true);
        if (OpenThread is { Ticket.Status: TicketStatus.Resolved })
        {
            await ChangeStatusCoreAsync(open.Ticket, TicketStatus.InProgress, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Takes an unassigned ticket, or one the viewer already holds. Taking a colleague's ticket needs the reassign right.</summary>
    public Task TakeAsync(TicketSummary ticket, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        return Access is { } a ? AssignAsync(ticket, a.Me, cancellationToken) : RefuseStaff();
    }

    /// <summary>Assigns <paramref name="ticket"/>. A ticket held by someone else needs <see cref="SupportAccess.CanReassign"/>.</summary>
    public async Task AssignAsync(TicketSummary ticket, string? assignee, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (_port is null || Access is not { IsStaff: true } access)
        {
            await RefuseStaff().ConfigureAwait(true);
            return;
        }

        if (ticket.AssignedTo is { } holder && !string.Equals(holder, access.Me, StringComparison.Ordinal) && !access.CanReassign)
        {
            Note = "This ticket is held by someone else. Taking it from them needs the reassign right.";
            Raise();
            return;
        }

        var result = await _port.AssignAsync(ticket.Id, assignee, cancellationToken).ConfigureAwait(true);
        Apply(result, "Assigned.", "The server refused the assignment.");
    }

    /// <summary>Changes the status of a ticket. A closed ticket stays closed; staff only.</summary>
    public async Task ChangeStatusAsync(TicketSummary ticket, TicketStatus target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!IsStaff)
        {
            await RefuseStaff().ConfigureAwait(true);
            return;
        }

        await ChangeStatusCoreAsync(ticket, target, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>True when the life-cycle allows <paramref name="from"/> to move to <paramref name="to"/>: forward only, except resolved back to in progress.</summary>
    public static bool CanMove(TicketStatus from, TicketStatus to) => from switch
    {
        TicketStatus.Closed => false,
        TicketStatus.Resolved => to is TicketStatus.InProgress or TicketStatus.Closed,
        TicketStatus.InProgress => to is TicketStatus.Resolved or TicketStatus.Closed,
        _ => to is TicketStatus.InProgress or TicketStatus.Resolved or TicketStatus.Closed,
    };

    private async Task ChangeStatusCoreAsync(TicketSummary ticket, TicketStatus target, CancellationToken cancellationToken)
    {
        if (_port is null)
        {
            return;
        }

        if (!CanMove(ticket.Status, target))
        {
            Note = ticket.Status == TicketStatus.Closed ? "A closed ticket stays closed." : $"A {SupportWords.Status(ticket.Status).ToLowerInvariant()} ticket cannot move to {SupportWords.Status(target).ToLowerInvariant()}.";
            Raise();
            return;
        }

        var result = await _port.ChangeStatusAsync(ticket.Id, target, cancellationToken).ConfigureAwait(true);
        Apply(result, $"Status is now {SupportWords.Status(target).ToLowerInvariant()}.", "The server refused the status change.");
    }

    private async Task PostAsync(string body, bool internalNote, CancellationToken cancellationToken)
    {
        if (_port is null || OpenThread is not { } open || string.IsNullOrWhiteSpace(body))
        {
            Note = "Open a ticket and write a message first.";
            Raise();
            return;
        }

        var result = await _port.PostAsync(open.Ticket.Id, body.Trim(), internalNote, cancellationToken).ConfigureAwait(true);
        if (result.IsOk)
        {
            OpenThread = open with { Messages = [.. open.Messages, result.Value!] };
            Note = internalNote ? "Internal note added." : "Reply sent.";
        }
        else
        {
            Note = result.Outcome == SupportOutcome.Unavailable ? "The server could not be reached. The reply was not sent." : "The server refused the message.";
        }

        Raise();
    }

    private void Apply(SupportResult<TicketSummary> result, string done, string refused)
    {
        if (result.IsOk)
        {
            var updated = result.Value!;
            var index = _tickets.FindIndex(t => t.Id == updated.Id);
            if (index >= 0)
            {
                _tickets[index] = updated;
            }

            if (OpenThread is { } open && open.Ticket.Id == updated.Id)
            {
                OpenThread = open with { Ticket = updated };
            }

            Note = done;
        }
        else
        {
            Note = result.Outcome switch
            {
                SupportOutcome.Unavailable => "The server could not be reached.",
                SupportOutcome.Denied => "You may not do that.",
                _ => refused,
            };
        }

        Raise();
    }

    private Task RefuseStaff()
    {
        Note = "Only support staff may do that.";
        Raise();
        return Task.CompletedTask;
    }

    private void ClearDraft()
    {
        DraftSubject = string.Empty;
        DraftBody = string.Empty;
        _draftLinks.Clear();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

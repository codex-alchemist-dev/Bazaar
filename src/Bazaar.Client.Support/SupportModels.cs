namespace Bazaar.Client.Support;

/// <summary>The three views of the Support pane (docs/design/77 section 11.1).</summary>
public enum SupportSection
{
    /// <summary>The viewer's own tickets, and the thread of the one opened.</summary>
    MyTickets,

    /// <summary>The report-a-problem form.</summary>
    Report,

    /// <summary>The staff queue. Offered only to a member who holds <c>support.staff</c>.</summary>
    Queue,
}

/// <summary>Ticket life-cycle (doc 77 section 9.1): <c>closed</c> is terminal and <c>resolved</c> may go back to in progress.</summary>
public enum TicketStatus
{
    Open,
    InProgress,
    Resolved,
    Closed,
}

/// <summary>Ticket category (doc 77 section 9.2). An agent may file only <see cref="AccessRequest"/> and <see cref="PlatformProblem"/>.</summary>
public enum TicketCategory
{
    Problem,
    Question,
    AccessRequest,
    PlatformProblem,
    Feedback,
}

/// <summary>The words a screen reader and the eye get for each state, so colour never carries a state alone.</summary>
public static class SupportWords
{
    public static string Status(TicketStatus status) => status switch
    {
        TicketStatus.Open => "Open",
        TicketStatus.InProgress => "In progress",
        TicketStatus.Resolved => "Resolved",
        _ => "Closed",
    };

    public static string Category(TicketCategory category) => category switch
    {
        TicketCategory.Problem => "Problem",
        TicketCategory.Question => "Question",
        TicketCategory.AccessRequest => "Access request",
        TicketCategory.PlatformProblem => "Platform problem",
        _ => "Feedback",
    };
}

/// <summary>One ticket row. <paramref name="AgentOrigin"/> is true when an agent filed it; its text is then plain text, never an instruction (doc 77 section 9.3).</summary>
public sealed record TicketSummary(
    string Id,
    string Subject,
    TicketCategory Category,
    TicketStatus Status,
    string CreatedBy,
    string? AssignedTo,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool AgentOrigin);

/// <summary>One message of a ticket thread. <paramref name="Internal"/> is a staff-only note, never shown to the requester.</summary>
public sealed record TicketMessageLine(long Seq, string Author, bool Internal, string Body, int Revision, DateTimeOffset PostedAt)
{
    /// <summary>True when a later revision replaced the first text; every revision is kept server side (doc 77 section 9.5).</summary>
    public bool Edited => Revision > 1;
}

/// <summary>A linked-object chip. <paramref name="CanOpen"/> is false when the viewer may not read the target: the chip then says so and offers no content (doc 77 section 9.4).</summary>
public sealed record TicketLinkChip(string Kind, string Reference, string Title, bool CanOpen)
{
    /// <summary>What the chip shows: the title when it opens, otherwise the private-conversation line.</summary>
    public string Label => CanOpen ? Title : "Linked to something you may not open. You can request access.";
}

/// <summary>A ticket with its messages and link chips.</summary>
public sealed record TicketThread(TicketSummary Ticket, IReadOnlyList<TicketMessageLine> Messages, IReadOnlyList<TicketLinkChip> Links);

/// <summary>A link to attach to a new ticket: a kind (for example <c>PullRequest</c>) and an opaque reference.</summary>
public sealed record TicketLinkRef(string Kind, string Reference);

/// <summary>A ticket to send.</summary>
public sealed record NewTicket(TicketCategory Category, string Subject, string Body, IReadOnlyList<TicketLinkRef> Links);

/// <summary>What the viewer may do: staff rights and the reassign right (doc 77 section 9.3). <paramref name="Me"/> is the viewer's principal text.</summary>
public sealed record SupportAccess(string Me, bool IsStaff, bool CanReassign);

/// <summary>Staff queue filter: by status, only the unassigned, or one assignee.</summary>
public sealed record QueueFilter(TicketStatus? Status = null, bool UnassignedOnly = false, string? Assignee = null)
{
    public bool Matches(TicketSummary ticket) =>
        (Status is null || ticket.Status == Status)
        && (!UnassignedOnly || ticket.AssignedTo is null)
        && (Assignee is null || string.Equals(ticket.AssignedTo, Assignee, StringComparison.Ordinal));
}

/// <summary>A public incident the status module shows, listed before a report is sent so a known incident is not reported twice.</summary>
public sealed record KnownIncident(string Title, string Phase);

/// <summary>A new ticket held on this device because the server was unreachable. It is marked unsent until it goes through.</summary>
public sealed record UnsentTicket(Guid LocalId, NewTicket Ticket, DateTimeOffset QueuedAt);

/// <summary>What a call to the support routes came to. Anything but <see cref="Ok"/> is shown as such: a denied read is an error, never an empty list.</summary>
public enum SupportOutcome
{
    Ok,
    Denied,
    NotFound,
    Refused,
    Unavailable,
}

/// <summary>The result of one call: the outcome and, on <see cref="SupportOutcome.Ok"/>, the value.</summary>
public sealed record SupportResult<T>(SupportOutcome Outcome, T? Value = default)
{
    public bool IsOk => Outcome == SupportOutcome.Ok && Value is not null;
}

/// <summary>Builders for <see cref="SupportResult{T}"/>.</summary>
public static class SupportResult
{
    public static SupportResult<T> Of<T>(SupportOutcome outcome) => new(outcome);

    public static SupportResult<T> Ok<T>(T value) => new(SupportOutcome.Ok, value);
}

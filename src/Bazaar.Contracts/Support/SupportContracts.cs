namespace Bazaar.Contracts.Support;

/// <summary>
/// The support routes the client and the server share (docs/design/77 section 9 and 11.1). Paths are relative to the server base address.
/// Every route needs the bearer credential. Statuses, categories and errors travel as the lower-case tokens in <see cref="SupportTokens"/>.
/// </summary>
public static class SupportRoutes
{
    /// <summary><c>GET</c>: who the caller is and whether they are staff, as a <see cref="SupportAccessDto"/>.</summary>
    public const string Access = "support/access";

    /// <summary><c>GET</c>: the tickets the caller may see (narrowed server side), as a <see cref="TicketSummaryDto"/> array. <c>POST</c>: opens one from a <see cref="NewTicketDto"/>.</summary>
    public const string Tickets = "support/tickets";

    /// <summary><c>GET</c> template: one thread as a <see cref="TicketThreadDto"/>. A ticket the caller may not read answers the same 404 as one that does not exist.</summary>
    public const string TicketTemplate = "support/tickets/{id}";

    /// <summary><c>POST</c> template: adds a message from a <see cref="PostMessageDto"/>.</summary>
    public const string MessagesTemplate = "support/tickets/{id}/messages";

    /// <summary><c>POST</c> template: changes the status from a <see cref="ChangeStatusDto"/>.</summary>
    public const string StatusTemplate = "support/tickets/{id}/status";

    /// <summary><c>POST</c> template: assigns or unassigns from an <see cref="AssignDto"/>.</summary>
    public const string AssignTemplate = "support/tickets/{id}/assign";

    /// <summary><c>GET</c> template: the ticket's links resolved for the caller, as a <see cref="TicketLinkChipDto"/> array.</summary>
    public const string LinksTemplate = "support/tickets/{id}/links";

    /// <summary><c>GET</c>: the open public incidents for the report form, as a <see cref="KnownIncidentDto"/> array.</summary>
    public const string OpenIncidents = "support/incidents/open";

    /// <summary>The path of one ticket.</summary>
    public static string Ticket(string id) => $"support/tickets/{Uri.EscapeDataString(id)}";

    /// <summary>The message path of one ticket.</summary>
    public static string Messages(string id) => $"{Ticket(id)}/messages";

    /// <summary>The status path of one ticket.</summary>
    public static string Status(string id) => $"{Ticket(id)}/status";

    /// <summary>The assign path of one ticket.</summary>
    public static string Assign(string id) => $"{Ticket(id)}/assign";

    /// <summary>The links path of one ticket.</summary>
    public static string Links(string id) => $"{Ticket(id)}/links";
}

/// <summary>The wire tokens of the support routes.</summary>
public static class SupportTokens
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string Resolved = "resolved";
    public const string Closed = "closed";

    public const string Problem = "problem";
    public const string Question = "question";
    public const string AccessRequest = "access_request";
    public const string PlatformProblem = "platform_problem";
    public const string Feedback = "feedback";

    /// <summary>Error tokens in <see cref="SupportErrorDto.Error"/>.</summary>
    public const string ErrorDenied = "denied";
    public const string ErrorNotFound = "not_found";
    public const string ErrorInvalid = "invalid";
    public const string ErrorRefused = "refused";
    public const string ErrorUnavailable = "unavailable";
}

/// <summary>One ticket row. <paramref name="AgentOrigin"/> is true when an agent filed it; its text is plain text, never an instruction (doc 77 section 9.3).</summary>
public sealed record TicketSummaryDto(
    string Id,
    string Subject,
    string Category,
    string Status,
    string CreatedBy,
    string? AssignedTo,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool AgentOrigin);

/// <summary>One message of a thread, the latest revision. <paramref name="Internal"/> is a staff-only note and is never sent to the requester.</summary>
public sealed record TicketMessageDto(long Seq, string Author, bool Internal, string Body, int Revision, DateTimeOffset PostedAt);

/// <summary>A linked-object chip. When <paramref name="CanOpen"/> is false the reference is blank and the title generic: no content of the target travels (doc 77 section 9.4).</summary>
public sealed record TicketLinkChipDto(string Kind, string Reference, string Title, bool CanOpen);

/// <summary>A ticket with its messages and link chips.</summary>
public sealed record TicketThreadDto(TicketSummaryDto Ticket, TicketMessageDto[] Messages, TicketLinkChipDto[] Links);

/// <summary>A link to attach to a new ticket: a kind (the name of a link kind, for example <c>PullRequest</c>) and an opaque reference.</summary>
public sealed record TicketLinkRefDto(string Kind, string Reference);

/// <summary>A new ticket.</summary>
public sealed record NewTicketDto(string Category, string Subject, string Body, TicketLinkRefDto[] Links);

/// <summary>A new message. <paramref name="Internal"/> asks for a staff-only note.</summary>
public sealed record PostMessageDto(string Body, bool Internal);

/// <summary>A status change to one of the status tokens.</summary>
public sealed record ChangeStatusDto(string Status);

/// <summary>An assignment. <paramref name="Assignee"/> is a principal text (<c>user:id</c>), or null to unassign.</summary>
public sealed record AssignDto(string? Assignee);

/// <summary>What the caller may do. <paramref name="Me"/> is the caller's principal text.</summary>
public sealed record SupportAccessDto(string Me, bool IsStaff, bool CanReassign);

/// <summary>A public incident listed before a report is sent, so a known incident is not reported twice.</summary>
public sealed record KnownIncidentDto(string Title, string Phase);

/// <summary>An error as data: a token from <see cref="SupportTokens"/> or a ticket error name in snake case. Never carries ticket content.</summary>
public sealed record SupportErrorDto(string Error);

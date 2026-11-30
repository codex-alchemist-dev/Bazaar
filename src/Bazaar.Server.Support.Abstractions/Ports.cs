using Cdax.Core;

namespace Bazaar.Server.Support.Abstractions;

/// <summary>Capability names (doc 77 section 15). The owner holds all by default; <see cref="File"/> is held by every human member.</summary>
public static class SupportCapabilities
{
    public const string File = "support.file";
    public const string Staff = "support.staff";
    public const string Reassign = "support.reassign";
    public const string ViewAll = "support.view.all";
    public const string Settings = "support.settings";
}

/// <summary>Answers whether a principal holds a capability. The host binds the roles module.</summary>
public interface ISupportCapabilityChecker
{
    ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct);
}

/// <summary>Tickets, messages and links (doc 77 section 9.2).</summary>
public interface ITicketService
{
    ValueTask<TicketResult> CreateAsync(NewTicket request, Principal actor, CancellationToken ct);

    ValueTask<TicketResult> GetAsync(TicketId id, Principal viewer, CancellationToken ct);

    ValueTask<MessageResult> PostAsync(TicketId id, NewMessage message, Principal actor, CancellationToken ct);

    /// <summary>Edits one of the author's own messages by appending a new revision. Every revision is kept.</summary>
    ValueTask<MessageResult> EditMessageAsync(TicketId id, long seq, string body, Principal actor, CancellationToken ct);

    ValueTask<TicketResult> ChangeStatusAsync(TicketId id, TicketStatus target, Principal actor, CancellationToken ct);

    ValueTask<TicketResult> AssignAsync(TicketId id, Principal? assignee, Principal actor, CancellationToken ct);

    ValueTask<TicketResult> AddLinkAsync(TicketId id, TicketLinkKind kind, string reference, Principal actor, CancellationToken ct);

    /// <summary>Narrowed to the viewer's own tickets for anyone who is not staff or a read-all holder.</summary>
    ValueTask<TicketPage> ListAsync(TicketQuery query, Principal viewer, CancellationToken ct);

    /// <summary>The latest revision of each message the viewer may see. Throws <see cref="TicketAccessDeniedException"/> when the viewer may not read the ticket.</summary>
    ValueTask<IReadOnlyList<TicketMessage>> MessagesAsync(TicketId id, Principal viewer, CancellationToken ct);

    /// <summary>The ticket's links, each resolved through its owning module. Throws <see cref="TicketAccessDeniedException"/> when the viewer may not read the ticket.</summary>
    ValueTask<IReadOnlyList<ResolvedTicketLink>> LinksAsync(TicketId id, Principal viewer, CancellationToken ct);
}

/// <summary>What an owning module says about a link target for one viewer.</summary>
public sealed record LinkResolution(string Title, string? DeepLink, bool CanOpen);

/// <summary>
/// A link as shown to a viewer. When the viewer may not open the target, <c>Title</c> is a generic phrase and <c>DeepLink</c> is null,
/// whatever the resolver returned. When no resolver answers, <c>Title</c> is the raw reference and <c>Resolved</c> is false.
/// </summary>
public sealed record ResolvedTicketLink(TicketLink Link, string Title, string? DeepLink, bool CanOpen, bool Resolved);

/// <summary>Implemented by the module that owns the linked thing (GC, Kodo, crash reports, GitHub). Soft: a missing resolver shows the raw reference.</summary>
public interface ITicketLinkResolver
{
    TicketLinkKind Kind { get; }

    ValueTask<LinkResolution> ResolveAsync(string reference, Principal viewer, CancellationToken ct);
}

/// <summary>A ticket named in a free-text reason that the viewer may see.</summary>
public sealed record ReasonTicketRef(TicketId Id, string Subject, TicketStatus Status);

/// <summary>For doc 72 and any other free-text reason field. A link is a resolution, never a requirement.</summary>
public interface ISupportReasonLinks
{
    /// <summary>Finds <c>TKT-</c> ids in the text. An id the viewer may see resolves; any other resolves to nothing and refuses nothing.</summary>
    ValueTask<IReadOnlyList<ReasonTicketRef>> ResolveReasonAsync(string freeText, Principal viewer, CancellationToken ct);

    ValueTask<TicketResult> CreateFromReasonAsync(NewTicket request, Principal actor, CancellationToken ct);
}

public enum SupportEventKind
{
    Opened,
    Message,
    StatusChanged,
    Assigned,
    Reassigned,
    LinkAdded,
    AutoClosed,
}

/// <summary>A ticket event. Content-free: the ticket id and subject only, never message bodies (doc 77 section 9.6).</summary>
public sealed record SupportEvent(SupportEventKind Kind, TicketId Ticket, string Subject, TicketStatus Status, Principal Actor, DateTimeOffset At);

/// <summary>Where ticket events go: the client stream, content-free push and the optional GC bridge implement it (doc 77 section 9.7).</summary>
public interface ISupportEventSink
{
    ValueTask OnEventAsync(SupportEvent e, CancellationToken ct);
}

/// <summary>The settings the service reads (doc 77 section 15). The default provider returns the shipped defaults.</summary>
public interface ISupportOptionsProvider
{
    SupportOptions Current { get; }
}

public sealed record SupportOptions
{
    public int AutoCloseDays { get; init; } = 14;

    public int UserMaxOpen { get; init; } = 20;

    public bool AgentFileEnabled { get; init; } = true;

    public int AgentMaxOpen { get; init; } = 3;

    public int AgentCooldownMinutes { get; init; } = 5;

    public IReadOnlyList<TicketCategory> AgentCategories { get; init; } = [TicketCategory.AccessRequest, TicketCategory.PlatformProblem];

    public bool ReassignRequiresOwner { get; init; } = true;

    public bool AttachmentsEnabled { get; init; }

    public int MessageMaxChars { get; init; } = 8000;
}

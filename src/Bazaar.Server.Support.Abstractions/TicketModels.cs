using System.Security.Cryptography;
using Cdax.Core;

namespace Bazaar.Server.Support.Abstractions;

public enum TicketStatus
{
    Open,
    InProgress,
    Resolved,
    Closed,
}

public enum TicketCategory
{
    Problem,
    Question,
    AccessRequest,
    PlatformProblem,
    Feedback,
}

/// <summary><c>Internal</c> is a staff-only note that never reaches the requester.</summary>
public enum MessageVisibility
{
    Public,
    Internal,
}

public enum TicketLinkKind
{
    PullRequest,
    Gc,
    GcMessage,
    CrashReport,
    KodoIncident,
    KodoAlert,
    StatusIncident,
    KanbanCard,
    VaultNote,
    AuditEvent,
    AccessRequest,
    Module,
    Blob,
}

/// <summary>A ticket id: <c>TKT-</c> plus 12 Crockford base32 characters, so it can be found in free text (doc 77 section 9.2).</summary>
public readonly record struct TicketId(string Value)
{
    public const string Prefix = "TKT-";
    public const int SuffixLength = 12;
    private const string _alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>A new random id (60 bits from the system CSPRNG).</summary>
    public static TicketId New()
    {
        Span<byte> bytes = stackalloc byte[SuffixLength];
        RandomNumberGenerator.Fill(bytes);
        Span<char> chars = stackalloc char[Prefix.Length + SuffixLength];
        Prefix.CopyTo(chars);
        for (var i = 0; i < SuffixLength; i++)
        {
            chars[Prefix.Length + i] = _alphabet[bytes[i] & 31];
        }

        return new TicketId(new string(chars));
    }

    /// <summary>Parses an id, ignoring case. Returns false for anything that is not a well-formed id.</summary>
    public static bool TryParse(string? text, out TicketId id)
    {
        id = default;
        if (text is null || text.Length != Prefix.Length + SuffixLength || !text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var upper = text.ToUpperInvariant();
        for (var i = Prefix.Length; i < upper.Length; i++)
        {
            if (!_alphabet.Contains(upper[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        id = new TicketId(upper);
        return true;
    }

    public bool IsWellFormed => TryParse(Value, out var parsed) && parsed.Value == Value;

    public override string ToString() => Value;
}

/// <summary>A ticket. <see cref="AgentOrigin"/> marks agent text as soft-tainted (doc 77 section 9.3).</summary>
public sealed record Ticket(
    TicketId Id,
    Principal CreatedBy,
    TicketCategory Category,
    string Subject,
    TicketStatus Status,
    Principal? AssignedTo,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool AgentOrigin,
    DateTimeOffset? ResolvedAt = null);

/// <summary>One revision of one message. Messages are append-only: an edit is a new revision (revision 1 is the original).</summary>
public sealed record TicketMessage(
    TicketId Ticket,
    long Seq,
    Principal Author,
    MessageVisibility Visibility,
    string Body,
    int Revision,
    DateTimeOffset PostedAt)
{
    public bool Edited => Revision > 1;
}

public sealed record TicketLink(TicketId Ticket, TicketLinkKind Kind, string Ref, Principal AddedBy, DateTimeOffset AddedAt);

public sealed record NewTicketLink(TicketLinkKind Kind, string Ref);

public sealed record NewTicket(TicketCategory Category, string Subject, string Body, IReadOnlyList<NewTicketLink>? Links = null);

public sealed record NewMessage(string Body, MessageVisibility Visibility = MessageVisibility.Public);

public sealed record TicketQuery(
    IReadOnlyCollection<TicketStatus>? Statuses = null,
    bool UnassignedOnly = false,
    Principal? AssignedTo = null,
    int Offset = 0,
    int Limit = 50);

public sealed record TicketPage(IReadOnlyList<Ticket> Items, int Total);

/// <summary>Why a request was refused. Errors are data at module boundaries (doc 77 section 9.2).</summary>
public enum TicketError
{
    NotFound,
    Forbidden,
    InvalidInput,
    InvalidTransition,
    Closed,
    QuotaExceeded,
    CategoryNotAllowed,
    Duplicate,
    Cooldown,
    InvalidAssignee,
    Disabled,
    Conflict,
}

public sealed record TicketResult(Ticket? Ticket, TicketError? Error = null, TicketId? DuplicateOf = null)
{
    public bool Succeeded => Error is null && Ticket is not null;

    public static TicketResult Ok(Ticket ticket) => new(ticket);

    public static TicketResult Fail(TicketError error, TicketId? duplicateOf = null) => new(null, error, duplicateOf);
}

public sealed record MessageResult(TicketMessage? Message, TicketError? Error = null)
{
    public bool Succeeded => Error is null && Message is not null;

    public static MessageResult Ok(TicketMessage message) => new(message);

    public static MessageResult Fail(TicketError error) => new(null, error);
}

/// <summary>
/// A conversation read was refused. This throws instead of returning an empty list: an empty list for a forbidden thread would
/// disclose that the ticket exists (doc 77 section 9.2). The same exception covers a ticket that does not exist.
/// </summary>
public sealed class TicketAccessDeniedException : Exception
{
    public TicketAccessDeniedException()
        : base("The ticket cannot be read.")
    {
    }

    public TicketAccessDeniedException(string message)
        : base(message)
    {
    }

    public TicketAccessDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

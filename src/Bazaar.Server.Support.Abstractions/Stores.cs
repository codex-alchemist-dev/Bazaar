using Cdax.Core;

namespace Bazaar.Server.Support.Abstractions;

/// <summary>
/// Which tickets a store call returns. Results are ordered by last activity, newest first. A null member means no constraint.
/// </summary>
public sealed record TicketFilter(
    Principal? CreatedBy = null,
    IReadOnlyCollection<TicketStatus>? Statuses = null,
    bool UnassignedOnly = false,
    Principal? AssignedTo = null,
    DateTimeOffset? UpdatedAtOrBefore = null,
    DateTimeOffset? CreatedAfter = null,
    int Offset = 0,
    int Limit = 50);

/// <summary>
/// Persistence for tickets (doc 77 section 16). The SQL ships in the Support module; the default store is in memory until a Postgres
/// provider binds this port. <c>support_message</c> is append-only: this port has no update or delete for messages.
/// </summary>
public interface ITicketStore
{
    /// <summary>Stores a new ticket with its first message and links. Returns false when the id is taken.</summary>
    ValueTask<bool> TryCreateAsync(Ticket ticket, TicketMessage first, IReadOnlyList<TicketLink> links, CancellationToken ct);

    ValueTask<Ticket?> GetAsync(TicketId id, CancellationToken ct);

    /// <summary>Replaces <paramref name="expected"/> with <paramref name="next"/> only if the stored ticket still equals <paramref name="expected"/>.</summary>
    ValueTask<bool> TryReplaceAsync(Ticket expected, Ticket replacement, CancellationToken ct);

    ValueTask<TicketPage> ListAsync(TicketFilter filter, CancellationToken ct);

    /// <summary>
    /// Appends a message row. Seq 0 allocates the next sequence number (revision 1); a positive Seq appends the next revision of that
    /// message. Returns null when the ticket, or the message being revised, does not exist.
    /// </summary>
    ValueTask<TicketMessage?> AppendMessageAsync(TicketMessage message, CancellationToken ct);

    /// <summary>Every revision of every message, ordered by Seq then Revision.</summary>
    ValueTask<IReadOnlyList<TicketMessage>> ListMessagesAsync(TicketId id, CancellationToken ct);

    /// <summary>Adds a link. Returns false when the same kind and reference are already linked.</summary>
    ValueTask<bool> AddLinkAsync(TicketLink link, CancellationToken ct);

    ValueTask<IReadOnlyList<TicketLink>> ListLinksAsync(TicketId id, CancellationToken ct);

    /// <summary>Appends to the event log and returns its sequence number.</summary>
    ValueTask<long> AppendEventAsync(SupportEvent e, CancellationToken ct);

    /// <summary>The creation time of the oldest open, unassigned ticket, or null when there is none.</summary>
    ValueTask<DateTimeOffset?> OldestUnassignedOpenAsync(CancellationToken ct);
}

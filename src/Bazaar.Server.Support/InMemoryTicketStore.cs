using Bazaar.Server.Support.Abstractions;

namespace Bazaar.Server.Support;

/// <summary>
/// In-memory <see cref="ITicketStore"/>. The Postgres store is a separate provider over the SQL in <c>Sql/components/support/</c>;
/// until it is bound this store is the default, so a restart loses state.
/// </summary>
public sealed class InMemoryTicketStore : ITicketStore
{
    private readonly object _gate = new();
    private readonly Dictionary<TicketId, Ticket> _tickets = [];
    private readonly Dictionary<TicketId, List<TicketMessage>> _messages = [];
    private readonly Dictionary<TicketId, List<TicketLink>> _links = [];
    private readonly List<SupportEvent> _events = [];

    public ValueTask<bool> TryCreateAsync(Ticket ticket, TicketMessage first, IReadOnlyList<TicketLink> links, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(links);
        lock (_gate)
        {
            if (_tickets.ContainsKey(ticket.Id))
            {
                return ValueTask.FromResult(false);
            }

            _tickets[ticket.Id] = ticket;
            _messages[ticket.Id] = [first with { Seq = 1, Revision = 1 }];
            _links[ticket.Id] = [.. links.DistinctBy(l => (l.Kind, l.Ref))];
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<Ticket?> GetAsync(TicketId id, CancellationToken ct)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_tickets.GetValueOrDefault(id));
        }
    }

    public ValueTask<bool> TryReplaceAsync(Ticket expected, Ticket replacement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(replacement);
        lock (_gate)
        {
            if (expected.Id != replacement.Id || !_tickets.TryGetValue(expected.Id, out var current) || current != expected)
            {
                return ValueTask.FromResult(false);
            }

            _tickets[expected.Id] = replacement;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<TicketPage> ListAsync(TicketFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        lock (_gate)
        {
            var matches = _tickets.Values.Where(t => Matches(t, filter))
                .OrderByDescending(t => t.UpdatedAt).ThenBy(t => t.Id.Value, StringComparer.Ordinal).ToList();
            var items = matches.Skip(Math.Max(0, filter.Offset)).Take(Math.Max(0, filter.Limit)).ToList();
            return ValueTask.FromResult(new TicketPage(items, matches.Count));
        }
    }

    public ValueTask<TicketMessage?> AppendMessageAsync(TicketMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            if (!_messages.TryGetValue(message.Ticket, out var list))
            {
                return ValueTask.FromResult<TicketMessage?>(null);
            }

            TicketMessage stored;
            if (message.Seq == 0)
            {
                stored = message with { Seq = (list.Count == 0 ? 0 : list.Max(m => m.Seq)) + 1, Revision = 1 };
            }
            else
            {
                var revisions = list.Where(m => m.Seq == message.Seq).ToList();
                if (revisions.Count == 0)
                {
                    return ValueTask.FromResult<TicketMessage?>(null);
                }

                stored = message with { Revision = revisions.Max(m => m.Revision) + 1 };
            }

            list.Add(stored);
            return ValueTask.FromResult<TicketMessage?>(stored);
        }
    }

    public ValueTask<IReadOnlyList<TicketMessage>> ListMessagesAsync(TicketId id, CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlyList<TicketMessage> result = _messages.TryGetValue(id, out var list)
                ? [.. list.OrderBy(m => m.Seq).ThenBy(m => m.Revision)]
                : [];
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<bool> AddLinkAsync(TicketLink link, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        lock (_gate)
        {
            if (!_links.TryGetValue(link.Ticket, out var list) || list.Any(l => l.Kind == link.Kind && l.Ref == link.Ref))
            {
                return ValueTask.FromResult(false);
            }

            list.Add(link);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<IReadOnlyList<TicketLink>> ListLinksAsync(TicketId id, CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlyList<TicketLink> result = _links.TryGetValue(id, out var list) ? [.. list.OrderBy(l => l.AddedAt)] : [];
            return ValueTask.FromResult(result);
        }
    }

    public ValueTask<long> AppendEventAsync(SupportEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        lock (_gate)
        {
            _events.Add(e);
            return ValueTask.FromResult((long)_events.Count);
        }
    }

    public ValueTask<DateTimeOffset?> OldestUnassignedOpenAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            var oldest = _tickets.Values.Where(t => t.Status == TicketStatus.Open && t.AssignedTo is null)
                .Select(t => (DateTimeOffset?)t.CreatedAt).Min();
            return ValueTask.FromResult(oldest);
        }
    }

    private static bool Matches(Ticket t, TicketFilter f) =>
        (f.CreatedBy is null || t.CreatedBy.Equals(f.CreatedBy))
        && (f.Statuses is null || f.Statuses.Contains(t.Status))
        && (!f.UnassignedOnly || t.AssignedTo is null)
        && (f.AssignedTo is null || f.AssignedTo.Equals(t.AssignedTo))
        && (f.UpdatedAtOrBefore is null || t.UpdatedAt <= f.UpdatedAtOrBefore)
        && (f.CreatedAfter is null || t.CreatedAt > f.CreatedAfter);
}

using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Npgsql;

namespace Bazaar.Server.Support.Postgres;

/// <summary>
/// <see cref="ITicketStore"/> over <c>support_ticket</c>, <c>support_message</c>, <c>support_link</c> and <c>support_event</c> (migration
/// <c>support/0001</c>, doc 77 section 16). <c>support_message</c> is append-only: this class issues only INSERT and SELECT for it.
/// A message sequence is allocated under a row lock on the ticket, so two writers never take the same number. The event log keeps the
/// ticket id, kind and actor only, never subjects or bodies (doc 77 section 9.6).
/// </summary>
public sealed class PostgresTicketStore(NpgsqlDataSource dataSource) : ITicketStore
{
    private const string _foreignKeyViolation = "23503";
    private const string _ticketColumns = "id, created_by, category, subject, status, assigned_to, agent_origin, created_at, updated_at, resolved_at";
    private const string _messageColumns = "ticket_id, seq, revision, author, visibility, body, posted_at";
    private const string _insertMessage =
        "INSERT INTO support_message (ticket_id, seq, revision, author, visibility, body, posted_at) VALUES ($1, $2, $3, $4, $5, $6, $7)";

    /// <inheritdoc />
    public async ValueTask<bool> TryCreateAsync(Ticket ticket, TicketMessage first, IReadOnlyList<TicketLink> links, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(links);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO support_ticket (" + _ticketColumns + ") VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10) ON CONFLICT (id) DO NOTHING",
            connection, tx))
        {
            insert.Parameters.AddWithValue(ticket.Id.Value);
            insert.Parameters.AddWithValue(ticket.CreatedBy.ToString());
            insert.Parameters.AddWithValue(ticket.Category.ToString());
            insert.Parameters.AddWithValue(ticket.Subject);
            insert.Parameters.AddWithValue(ticket.Status.ToString());
            insert.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = ticket.AssignedTo?.ToString() });
            insert.Parameters.AddWithValue(ticket.AgentOrigin);
            insert.Parameters.AddWithValue(Utc(ticket.CreatedAt));
            insert.Parameters.AddWithValue(Utc(ticket.UpdatedAt));
            insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = ticket.ResolvedAt is { } r ? Utc(r) : null });
            if (await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
            {
                return false;
            }
        }

        await InsertMessageAsync(connection, tx, first with { Ticket = ticket.Id, Seq = 1, Revision = 1 }, ct).ConfigureAwait(false);
        foreach (var link in links.DistinctBy(l => (l.Kind, l.Ref)))
        {
            await InsertLinkAsync(connection, tx, link with { Ticket = ticket.Id }, ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask<Ticket?> GetAsync(TicketId id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _ticketColumns + " FROM support_ticket WHERE id = $1");
        cmd.Parameters.AddWithValue(id.Value);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadTicket(reader) : null;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryReplaceAsync(Ticket expected, Ticket replacement, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(replacement);
        if (expected.Id != replacement.Id)
        {
            return false;
        }

        // Compare-and-set on every column of the expected ticket; IS NOT DISTINCT FROM makes a null match a null.
        await using var cmd = dataSource.CreateCommand(
            "UPDATE support_ticket SET category = $11, subject = $12, status = $13, assigned_to = $14, updated_at = $15, resolved_at = $16 " +
            "WHERE id = $1 AND created_by = $2 AND category = $3 AND subject = $4 AND status = $5 AND assigned_to IS NOT DISTINCT FROM $6 " +
            "AND agent_origin = $7 AND created_at = $8 AND updated_at = $9 AND resolved_at IS NOT DISTINCT FROM $10");
        cmd.Parameters.AddWithValue(expected.Id.Value);
        cmd.Parameters.AddWithValue(expected.CreatedBy.ToString());
        cmd.Parameters.AddWithValue(expected.Category.ToString());
        cmd.Parameters.AddWithValue(expected.Subject);
        cmd.Parameters.AddWithValue(expected.Status.ToString());
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = expected.AssignedTo?.ToString() });
        cmd.Parameters.AddWithValue(expected.AgentOrigin);
        cmd.Parameters.AddWithValue(Utc(expected.CreatedAt));
        cmd.Parameters.AddWithValue(Utc(expected.UpdatedAt));
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = expected.ResolvedAt is { } er ? Utc(er) : null });
        cmd.Parameters.AddWithValue(replacement.Category.ToString());
        cmd.Parameters.AddWithValue(replacement.Subject);
        cmd.Parameters.AddWithValue(replacement.Status.ToString());
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = replacement.AssignedTo?.ToString() });
        cmd.Parameters.AddWithValue(Utc(replacement.UpdatedAt));
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = replacement.ResolvedAt is { } rr ? Utc(rr) : null });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async ValueTask<TicketPage> ListAsync(TicketFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var where = new List<string>();
        var parameters = new List<NpgsqlParameter>();
        if (filter.CreatedBy is { } createdBy)
        {
            parameters.Add(new NpgsqlParameter<string> { TypedValue = createdBy.ToString() });
            where.Add("created_by = $" + parameters.Count);
        }

        if (filter.Statuses is { } statuses)
        {
            parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. statuses.Select(s => s.ToString())] });
            where.Add("status = ANY($" + parameters.Count + ")");
        }

        if (filter.UnassignedOnly)
        {
            where.Add("assigned_to IS NULL");
        }

        if (filter.AssignedTo is { } assignedTo)
        {
            parameters.Add(new NpgsqlParameter<string> { TypedValue = assignedTo.ToString() });
            where.Add("assigned_to = $" + parameters.Count);
        }

        if (filter.UpdatedAtOrBefore is { } updatedBefore)
        {
            parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Utc(updatedBefore) });
            where.Add("updated_at <= $" + parameters.Count);
        }

        if (filter.CreatedAfter is { } createdAfter)
        {
            parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = Utc(createdAfter) });
            where.Add("created_at > $" + parameters.Count);
        }

        var clause = where.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", where);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);

        long total;
        await using (var count = new NpgsqlCommand("SELECT count(*) FROM support_ticket" + clause, connection))
        {
            foreach (var p in parameters)
            {
                count.Parameters.Add(Copy(p));
            }

            total = (long)(await count.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }

        var items = new List<Ticket>();
        await using (var page = new NpgsqlCommand(
            "SELECT " + _ticketColumns + " FROM support_ticket" + clause +
            " ORDER BY updated_at DESC, id COLLATE \"C\" LIMIT $" + (parameters.Count + 1) + " OFFSET $" + (parameters.Count + 2),
            connection))
        {
            foreach (var p in parameters)
            {
                page.Parameters.Add(Copy(p));
            }

            page.Parameters.Add(new NpgsqlParameter<long> { TypedValue = Math.Max(0, filter.Limit) });
            page.Parameters.Add(new NpgsqlParameter<long> { TypedValue = Math.Max(0, filter.Offset) });
            await using var reader = await page.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                items.Add(ReadTicket(reader));
            }
        }

        return new TicketPage(items, checked((int)total));
    }

    /// <inheritdoc />
    public async ValueTask<TicketMessage?> AppendMessageAsync(TicketMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // The ticket row lock serialises writers of one ticket, so the next seq or revision is never taken twice.
        await using (var lockRow = new NpgsqlCommand("SELECT 1 FROM support_ticket WHERE id = $1 FOR UPDATE", connection, tx))
        {
            lockRow.Parameters.AddWithValue(message.Ticket.Value);
            if (await lockRow.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            {
                return null;
            }
        }

        long seq;
        int revision;
        if (message.Seq == 0)
        {
            await using var next = new NpgsqlCommand("SELECT COALESCE(MAX(seq), 0) + 1 FROM support_message WHERE ticket_id = $1", connection, tx);
            next.Parameters.AddWithValue(message.Ticket.Value);
            seq = (long)(await next.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            revision = 1;
        }
        else
        {
            await using var latest = new NpgsqlCommand("SELECT MAX(revision) FROM support_message WHERE ticket_id = $1 AND seq = $2", connection, tx);
            latest.Parameters.AddWithValue(message.Ticket.Value);
            latest.Parameters.AddWithValue(message.Seq);
            if (await latest.ExecuteScalarAsync(ct).ConfigureAwait(false) is not int current)
            {
                return null;
            }

            seq = message.Seq;
            revision = current + 1;
        }

        var stored = message with { Seq = seq, Revision = revision };
        await InsertMessageAsync(connection, tx, stored, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return stored with { PostedAt = Utc(stored.PostedAt) };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TicketMessage>> ListMessagesAsync(TicketId id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT " + _messageColumns + " FROM support_message WHERE ticket_id = $1 ORDER BY seq, revision");
        cmd.Parameters.AddWithValue(id.Value);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<TicketMessage>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TicketMessage(
                new TicketId(reader.GetString(0)), reader.GetInt64(1), Principal.Parse(reader.GetString(3)),
                Enum.Parse<MessageVisibility>(reader.GetString(4)), reader.GetString(5), reader.GetInt32(2), reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<bool> AddLinkAsync(TicketLink link, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            return await InsertLinkAsync(connection, null, link, ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == _foreignKeyViolation)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<TicketLink>> ListLinksAsync(TicketId id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT ticket_id, kind, ref, added_by, added_at FROM support_link WHERE ticket_id = $1 ORDER BY added_at, kind, ref COLLATE \"C\"");
        cmd.Parameters.AddWithValue(id.Value);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<TicketLink>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TicketLink(
                new TicketId(reader.GetString(0)), Enum.Parse<TicketLinkKind>(reader.GetString(1)), reader.GetString(2),
                Principal.Parse(reader.GetString(3)), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return list;
    }

    /// <inheritdoc />
    public async ValueTask<long> AppendEventAsync(SupportEvent e, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        await using var cmd = dataSource.CreateCommand("INSERT INTO support_event (ticket_id, kind, actor, at) VALUES ($1, $2, $3, $4) RETURNING seq");
        cmd.Parameters.AddWithValue(e.Ticket.Value);
        cmd.Parameters.AddWithValue(e.Kind.ToString());
        cmd.Parameters.AddWithValue(e.Actor.ToString());
        cmd.Parameters.AddWithValue(Utc(e.At));
        return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <inheritdoc />
    public async ValueTask<DateTimeOffset?> OldestUnassignedOpenAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT min(created_at) FROM support_ticket WHERE status = 'Open' AND assigned_to IS NULL");
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is DateTime value
            ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc))
            : null;
    }

    private static async Task InsertMessageAsync(NpgsqlConnection connection, NpgsqlTransaction tx, TicketMessage m, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(_insertMessage, connection, tx);
        cmd.Parameters.AddWithValue(m.Ticket.Value);
        cmd.Parameters.AddWithValue(m.Seq);
        cmd.Parameters.AddWithValue(m.Revision);
        cmd.Parameters.AddWithValue(m.Author.ToString());
        cmd.Parameters.AddWithValue(m.Visibility.ToString());
        cmd.Parameters.AddWithValue(m.Body);
        cmd.Parameters.AddWithValue(Utc(m.PostedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> InsertLinkAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, TicketLink l, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO support_link (ticket_id, kind, ref, added_by, added_at) VALUES ($1, $2, $3, $4, $5) ON CONFLICT DO NOTHING", connection, tx);
        cmd.Parameters.AddWithValue(l.Ticket.Value);
        cmd.Parameters.AddWithValue(l.Kind.ToString());
        cmd.Parameters.AddWithValue(l.Ref);
        cmd.Parameters.AddWithValue(l.AddedBy.ToString());
        cmd.Parameters.AddWithValue(Utc(l.AddedAt));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private static Ticket ReadTicket(NpgsqlDataReader reader) => new(
        new TicketId(reader.GetString(0)),
        Principal.Parse(reader.GetString(1)),
        Enum.Parse<TicketCategory>(reader.GetString(2)),
        reader.GetString(3),
        Enum.Parse<TicketStatus>(reader.GetString(4)),
        reader.IsDBNull(5) ? null : Principal.Parse(reader.GetString(5)),
        reader.GetFieldValue<DateTimeOffset>(7),
        reader.GetFieldValue<DateTimeOffset>(8),
        reader.GetBoolean(6),
        reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9));

    private static NpgsqlParameter Copy(NpgsqlParameter p) => p switch
    {
        NpgsqlParameter<string> s => new NpgsqlParameter<string> { TypedValue = s.TypedValue },
        NpgsqlParameter<string[]> a => new NpgsqlParameter<string[]> { TypedValue = a.TypedValue },
        NpgsqlParameter<DateTimeOffset> d => new NpgsqlParameter<DateTimeOffset> { TypedValue = d.TypedValue },
        _ => throw new InvalidOperationException("Unsupported filter parameter."),
    };

    /// <summary>The instant as UTC, kept to the microsecond Postgres stores, so a value read back equals the value written.</summary>
    private static DateTimeOffset Utc(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }
}

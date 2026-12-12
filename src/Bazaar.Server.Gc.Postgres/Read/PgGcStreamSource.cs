using Bazaar.Contracts.Wire;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Wire.Sync;
using Npgsql;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// The Postgres side of the wire's GC reads (doc 02 WP3, doc 04 replay). It maps the log onto <c>(n, ev)</c> like this:
/// <c>n</c> is the seq of the message's first event, and <c>ev</c> is the seq of the event that wrote the current version.
/// An edit therefore takes an <c>ev</c> and no <c>n</c>, as doc 02 requires, and both counters are gap-free and ordered per GC.
/// Only message events reach the stream. Every other event is skipped.
/// </summary>
/// <remarks>
/// Access is not checked here: the caller has passed <see cref="IGcAccessPolicy"/>. The current-version join looks at every
/// message in the GC, so a page costs O(messages). A current-version index is the follow-up if the S3 numbers show it.
/// </remarks>
public sealed class PgGcStreamSource(
    NpgsqlDataSource dataSource,
    IGcBodyCodec bodies,
    IGcAuthorBadgeSource? badges = null,
    IGcMessageCostSource? costs = null,
    Bazaar.Server.Gc.Refs.IGcMessageRefSource? refs = null) : IGcStreamSource, IGcHistorySource, IGcAgentContextReader
{
    // One row per message: its current version, plus the first event's reply and mentions. @SOURCE is the message source.
    private const string _select = """
        SELECT m.message_id, m.first_seq, m.author_id, v.version, v.seq AS ev, v.body_ct, v.body_nonce, v.key_id,
               v.created_at, e.reply_to_seq, v.withdrawn_by_import,
               ARRAY(SELECT x.target_principal_id FROM gc_mention x
                     WHERE x.gc_id = m.gc_id AND x.seq = m.first_seq ORDER BY x.target_principal_id) AS mentions,
               e.author_kind
        FROM @SOURCE
        CROSS JOIN LATERAL (
            SELECT version, seq, body_ct, body_nonce, key_id, created_at, withdrawn_by_import
            FROM gc_message_version
            WHERE gc_id = m.gc_id AND message_id = m.message_id
            ORDER BY version DESC
            LIMIT 1) v
        JOIN gc_event e ON e.gc_id = m.gc_id AND e.seq = m.first_seq
        """;

    // [PROPOSED] Prefilter for the paged reads (audit 2026-11-30, scaling). A message can pass the page's "cur.ev > $4" only if its current
    // version has seq > $4, and the current version is one of the message's versions, so only messages that have SOME version with
    // seq > $4 can pass. Dropping the others changes no result row. It lets the (gc_id, seq) index of gc/0008 find the few candidates
    // instead of visiting every message. The "(cur.first_seq > $2 OR cur.ev > $3)" and ORDER BY / LIMIT parts are untouched.
    private static string HasVersionAfterEv(string message) =>
        message + ".message_id IN (SELECT pv.message_id FROM gc_message_version pv WHERE pv.gc_id = $1 AND pv.seq > $4)";

    private static readonly string _readSql = Wrap(
        "(SELECT * FROM gc_message mm WHERE mm.gc_id = $1 AND " + HasVersionAfterEv("mm") + ") m",
        "WHERE (cur.first_seq > $2 OR cur.ev > $3) AND cur.ev > $4 ORDER BY cur.ev LIMIT $5");

    private static readonly string _tailSql = Wrap(
        "(SELECT * FROM gc_message WHERE gc_id = $1 ORDER BY first_seq DESC LIMIT $2) m",
        "ORDER BY cur.first_seq");

    // The agent-context variants of the two reads above (doc 01, "Provenance and trust": context builders never deliver quarantined
    // events). The predicate sits inside the message source, before the LIMIT, so a page is still full when quarantined messages are skipped.
    private static readonly string _contextReadSql = Wrap(
        "(SELECT * FROM gc_message mm WHERE mm.gc_id = $1 AND " + HasVersionAfterEv("mm") + " AND " + GcQuarantineSql.NotQuarantined("mm") + ") m",
        "WHERE (cur.first_seq > $2 OR cur.ev > $3) AND cur.ev > $4 ORDER BY cur.ev LIMIT $5");

    private static readonly string _contextTailSql = Wrap(
        "(SELECT * FROM gc_message mm WHERE mm.gc_id = $1 AND " + GcQuarantineSql.NotQuarantined("mm") + " ORDER BY mm.first_seq DESC LIMIT $2) m",
        "ORDER BY cur.first_seq");

    private static readonly string _historySql = Wrap(
        "(SELECT * FROM gc_message WHERE gc_id = $1 AND first_seq < $2 ORDER BY first_seq DESC LIMIT $3) m",
        "ORDER BY cur.first_seq");

    // Fills the message source into _select and applies the page's own WHERE, ORDER and LIMIT to the current-version rows.
    private static string Wrap(string source, string tail) =>
        "SELECT * FROM (" + _select.Replace("@SOURCE", source, StringComparison.Ordinal) + ") cur " + tail;

    // The newest message seq and the newest message event seq (every version is an event, so ev = its seq).
    private const string _headSql = """
        SELECT (SELECT m.first_seq FROM gc_message m WHERE m.gc_id = g.gc_id ORDER BY m.first_seq DESC LIMIT 1),
               (SELECT e.seq FROM gc_event e WHERE e.gc_id = g.gc_id AND e.message_id IS NOT NULL ORDER BY e.seq DESC LIMIT 1)
        FROM gc g
        WHERE g.gc_id = $1
        """;

    private const string _unreadSql = """
        SELECT COUNT(*)
        FROM gc_message m
        WHERE m.gc_id = $1
          AND m.first_seq > COALESCE((SELECT r.last_read_seq FROM read_state r WHERE r.principal_id = $2 AND r.gc_id = $1), 0)
        """;

    /// <inheritdoc />
    public async ValueTask<GcHead?> GetHeadAsync(Guid gcId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_headSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new GcHead(reader.IsDBNull(0) ? 0 : reader.GetInt64(0), reader.IsDBNull(1) ? 0 : reader.GetInt64(1));
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<WireGcMessage>> ReadAsync(
        Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_readSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = after });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = editAfter });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = afterEv });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        return await ReadMessagesAsync(cmd, gcId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    async ValueTask<IReadOnlyList<WireGcMessage>> IGcAgentContextReader.ReadAsync(
        Guid gcId, long after, long editAfter, long afterEv, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_contextReadSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = after });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = editAfter });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = afterEv });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        return await ReadMessagesAsync(cmd, gcId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    async ValueTask<IReadOnlyList<WireGcMessage>> IGcAgentContextReader.ReadTailAsync(Guid gcId, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_contextTailSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        return await ReadMessagesAsync(cmd, gcId, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<WireGcMessage>> ReadTailAsync(Guid gcId, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_tailSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit });
        return await ReadMessagesAsync(cmd, gcId, ct).ConfigureAwait(false);
    }

    /// <summary>Up to <paramref name="limit"/> messages with <c>n</c> below <paramref name="before"/>, oldest first, and whether older ones remain.</summary>
    public async ValueTask<GcPage> ReadHistoryAsync(Guid gcId, long before, int limit, CancellationToken ct)
    {
        // One extra row tells whether an older page exists without a second query.
        await using var cmd = dataSource.CreateCommand(_historySql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = before });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = limit + 1 });
        var rows = await ReadMessagesAsync(cmd, gcId, ct).ConfigureAwait(false);
        var hasMore = rows.Count > limit;
        return new GcPage(hasMore ? rows.Skip(rows.Count - limit).ToList() : rows, hasMore);
    }

    /// <inheritdoc />
    public async ValueTask<int> CountUnreadAsync(Guid gcId, Guid viewerId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_unreadSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = gcId });
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = viewerId });
        return (int)(long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
    }

    private async Task<List<WireGcMessage>> ReadMessagesAsync(NpgsqlCommand cmd, Guid gcId, CancellationToken ct)
    {
        // Read every row first and open the bodies after the reader is closed. Opening a body fetches its key through the same
        // pool, so doing it mid-read held one connection while asking for a second: with as many concurrent replays as the pool
        // has connections (100) every replay waited for a connection the others held, and all of them stalled until the pool timeout
        // (chaos run: 100 subscribers to a 300-message GC got nothing for 15 s and six never got their replay).
        var rows = new List<(WireGcMessage Message, bool Withdrawn, byte[]? Ciphertext, byte[]? Nonce, Guid KeyId, string AuthorName)>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                // A withdrawn version keeps its text in history; the view shows a placeholder instead (doc 44, 8.8).
                var withdrawn = !reader.IsDBNull(10);
                rows.Add((
                    new WireGcMessage(
                        gcId,
                        N: reader.GetInt64(1),
                        Ev: reader.GetInt64(4),
                        MessageId: reader.GetGuid(0),
                        AuthorId: reader.GetGuid(2),
                        Text: string.Empty,
                        Ts: reader.GetFieldValue<DateTimeOffset>(8),
                        Edited: reader.GetInt32(3) > 1,
                        Mentions: reader.GetFieldValue<Guid[]>(11),
                        ReplyToN: reader.IsDBNull(9) ? null : reader.GetInt64(9),
                        Withdrawn: withdrawn),
                    withdrawn,
                    reader.IsDBNull(5) ? null : reader.GetFieldValue<byte[]>(5),
                    reader.IsDBNull(6) ? null : reader.GetFieldValue<byte[]>(6),
                    reader.IsDBNull(7) ? Guid.Empty : reader.GetGuid(7),
                    reader.GetString(12)));
            }
        }

        var items = new List<WireGcMessage>(rows.Count);
        var authors = new List<GcBadgeAuthor>(rows.Count);
        foreach (var (message, withdrawn, ciphertext, nonce, keyId, authorName) in rows)
        {
            // A tombstone has no body (docs/design/04): its text is empty.
            var text = string.Empty;
            if (withdrawn)
            {
                text = GcBodyText.WithdrawnText;
            }
            else if (ciphertext is not null)
            {
                text = await bodies.OpenAsync(ciphertext, keyId, nonce ?? [], ct).ConfigureAwait(false) ?? GcBodyText.ErasedText;
            }

            items.Add(message with { Text = text });
            authors.Add(new GcBadgeAuthor(message.AuthorId, authorName));
        }

        return await DecorateAsync(gcId, items, authors, ct).ConfigureAwait(false);
    }

    // Fills the optional wire 1.1 badge fields (doc 02). A missing source or an unknown author leaves them null.
    private async Task<List<WireGcMessage>> DecorateAsync(Guid gcId, List<WireGcMessage> items, List<GcBadgeAuthor> authors, CancellationToken ct)
    {
        if (items.Count == 0 || (badges is null && costs is null && refs is null))
            return items;

        var badgeById = badges is null
            ? null
            : await badges.GetBadgesAsync(authors.Distinct().ToArray(), ct).ConfigureAwait(false);
        var costById = costs is null
            ? null
            : await costs.GetCostsAsync(gcId, items.Select(i => i.MessageId).Distinct().ToArray(), ct).ConfigureAwait(false);

        // Wire 1.6 attachments (doc 02, "Message references on the wire"): one query for the page, keyed by the message's first seq.
        var refsByN = refs is null
            ? null
            : await refs.GetRefsAsync(gcId, items.Select(i => i.N).Distinct().ToArray(), ct).ConfigureAwait(false);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (refsByN is not null && refsByN.TryGetValue(item.N, out var attached))
                item = item with { Refs = attached };
            if (badgeById is not null && badgeById.TryGetValue(item.AuthorId, out var badge))
                item = item with { AuthorRole = badge.Role, AuthorModel = badge.Model, AuthorName = badge.Name };
            if (costById is not null && costById.TryGetValue(item.MessageId, out var cost))
                item = item with { CostAmount = cost.Amount, CostUnit = cost.Unit };
            items[i] = item;
        }

        return items;
    }
}

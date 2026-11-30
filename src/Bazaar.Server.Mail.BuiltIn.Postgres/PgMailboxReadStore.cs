using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Postgres <see cref="IMailboxReadStore"/> over <c>mail_message</c> (migrations mail/0021, mail/0022 and mail/0023). Every query is
/// keyed by the mailbox id and joins nothing a client chooses, so a session can reach only its own mailbox. A message is visible only
/// when its state says it was accepted (inbound received, delivered or released; outbound sent), it has a body and a UID, it was not
/// expunged, and no held, reported or purged quarantine entry exists for the same mailbox and message id. The visible set is a
/// whitelist of states, so a state added later is invisible until it is added here.
/// </summary>
/// <remarks>
/// The raw message is stored sealed in <c>body_ct</c>, <c>body_nonce</c> and <c>body_key_id</c> (doc 22: never in clear). It is opened
/// through <see cref="IColumnSealer"/> with table <c>mail_message</c>, column <c>body</c>, the message id as row key and scope
/// <see cref="BodyScope"/>; whoever stores a delivered message must seal it the same way. The size is the ciphertext length minus the
/// 16-byte GCM tag, so listing never opens a body. Without a sealer a body is unreadable and <see cref="ReadAsync"/> answers null.
/// </remarks>
public sealed class PgMailboxReadStore(NpgsqlDataSource dataSource, IColumnSealer? sealer = null) : IMailboxReadStore
{
    /// <summary>The sealing scope of stored message bodies.</summary>
    public const string BodyScope = "mail";

    private const int _gcmTagBytes = 16;

    // The shared FROM and WHERE of "the messages this mailbox may see". $1 is the mailbox id.
    private const string _visibleFrom = """
        FROM mail_message m
        JOIN mail_mailbox mb ON mb.id = m.mailbox_id
        JOIN mail_domain d ON d.id = mb.domain_id
        WHERE m.mailbox_id = $1
          AND m.imap_uid IS NOT NULL AND m.imap_expunged_at IS NULL AND m.body_ct IS NOT NULL
          AND NOT EXISTS (
              SELECT 1 FROM mail_quarantine q
              WHERE q.domain = d.domain AND q.local_part = mb.local_part
                AND q.rfc_message_id = m.rfc_message_id
                AND q.state IN ('held', 'reported', 'purged'))
        """;

    private const string _inboxFilter = " AND m.direction = 'inbound' AND m.state IN ('received', 'delivered', 'released')";

    private const string _sentFilter = " AND m.direction = 'outbound' AND m.state = 'sent'";

    private static string Filter(MailFolder folder) => folder == MailFolder.Inbox ? _inboxFilter : _sentFilter;

    /// <inheritdoc />
    public async Task<MailFolderStatus> GetStatusAsync(Guid mailboxId, MailFolder folder, CancellationToken ct)
    {
        long validity = 1;
        long next = 1;
        await using (var cmd = dataSource.CreateCommand("SELECT imap_uidvalidity, imap_uidnext FROM mail_mailbox WHERE id = $1"))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailboxId });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                // An unknown mailbox looks like an empty one: nothing is visible, and nothing says it does not exist.
                return new MailFolderStatus(1, 1, 0, 0);
            }

            validity = reader.GetInt64(0);
            next = reader.GetInt64(1);
        }

        await using var count = dataSource.CreateCommand("SELECT count(*), count(*) FILTER (WHERE (m.imap_flags & 1) = 0) " + _visibleFrom + Filter(folder));
        count.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailboxId });
        await using var counts = await count.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await counts.ReadAsync(ct).ConfigureAwait(false);
        return new MailFolderStatus(validity, next, (int)counts.GetInt64(0), (int)counts.GetInt64(1));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MailMessageSummary>> ListAsync(Guid mailboxId, MailFolder folder, int max, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT m.imap_uid, m.imap_flags, octet_length(m.body_ct) - " + _gcmTagBytes + ", COALESCE(m.received_at, m.created_at), m.from_addr "
            + _visibleFrom + Filter(folder) + " ORDER BY m.imap_uid DESC LIMIT $2");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailboxId });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Max(1, max) });
        var rows = new List<MailMessageSummary>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new MailMessageSummary(
                reader.GetInt64(0),
                (MailMarks)reader.GetInt16(1),
                Math.Max(0, reader.GetInt32(2)),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        rows.Reverse();
        return rows;
    }

    /// <inheritdoc />
    public async Task<byte[]?> ReadAsync(Guid mailboxId, MailFolder folder, long uid, CancellationToken ct)
    {
        if (sealer is null)
        {
            return null;
        }

        await using var cmd = dataSource.CreateCommand("SELECT m.id, m.body_key_id, m.body_ct, m.body_nonce " + _visibleFrom + Filter(folder) + " AND m.imap_uid = $2");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailboxId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = uid });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false) || reader.IsDBNull(1))
        {
            return null;
        }

        var id = reader.GetGuid(0);
        var sealedValue = new SealedColumnValue((byte[])reader.GetValue(2), (byte[])reader.GetValue(3), reader.GetGuid(1));
        try
        {
            return await sealer.OpenAsync(sealedValue, new ColumnSealContext("mail_message", "body", id.ToString("D"), BodyScope), ct).ConfigureAwait(false);
        }
        catch (ColumnSealException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<MailMarks?> UpdateFlagsAsync(Guid mailboxId, MailFolder folder, long uid, MailMarks add, MailMarks remove, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE mail_message SET imap_flags = ((imap_flags | $3) & ~$4)::smallint WHERE id IN (SELECT m.id " + _visibleFrom + Filter(folder)
            + " AND m.imap_uid = $2) RETURNING imap_flags");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailboxId });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = uid });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = (int)add });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = (int)remove });
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is short flags ? (MailMarks)flags : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<long>> ExpungeAsync(Guid mailboxId, MailFolder folder, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "UPDATE mail_message SET imap_expunged_at = now() WHERE id IN (SELECT m.id " + _visibleFrom + Filter(folder)
            + " AND (m.imap_flags & 8) <> 0) RETURNING imap_uid");
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailboxId });
        var uids = new List<long>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            uids.Add(reader.GetInt64(0));
        }

        uids.Sort();
        return uids;
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.Server.Mail.Delivery.Postgres;

/// <summary>What a retry needs to rebuild a send. Sealed as one value; never stored in clear.</summary>
internal sealed record OutboundPayload(string Domain, string Local, string[] To, string Subject, string Text);

[JsonSerializable(typeof(OutboundPayload))]
internal sealed partial class OutboundPayloadJson : JsonSerializerContext;

/// <summary>
/// Postgres <see cref="IOutboundMailStore"/> over <c>mail_message</c> and <c>mail_outbound</c> (migrations mail/0021 and mail/0025;
/// docs/design/22-email-subsystem.md, "Durable outbound store and the Sent copy", PROPOSED). The Sent copy is sealed like an inbound body (table
/// <c>mail_message</c>, column <c>body</c>, row key the message id, scope <see cref="PgMailDeliveryStore.BodyScope"/>), so the IMAP read store opens
/// it unchanged; the rebuild payload is sealed with table <c>mail_outbound</c>, column <c>payload</c>, row key the idempotency key. Without a
/// sealer nothing is stored and nothing is read. Every statement is parameterised; reason codes are fixed words, never exception text.
/// </summary>
public sealed class PgOutboundMailStore(NpgsqlDataSource dataSource, IColumnSealer? sealer = null) : IOutboundMailStore
{
    private const string _mailboxSql = """
        SELECT m.id
        FROM mail_mailbox m
        JOIN mail_domain d ON d.id = m.domain_id
        WHERE d.domain = $1 AND m.local_part = $2 AND d.state = 'active' AND m.state = 'active'
        """;

    // The conflict target is the partial unique index of mail/0021 (mailbox, direction, rfc_message_id).
    private const string _insertMessageSql = """
        INSERT INTO mail_message
            (id, mailbox_id, direction, rfc_message_id, from_addr, state, body_key_id, body_ct, body_nonce)
        VALUES ($1, $2, 'outbound', $3, $4, 'queued', $5, $6, $7)
        ON CONFLICT (mailbox_id, direction, rfc_message_id) WHERE rfc_message_id IS NOT NULL DO NOTHING
        RETURNING id
        """;

    private const string _insertOutboundSql = """
        INSERT INTO mail_outbound (idempotency_key, message_id, status, attempts, payload_key_id, payload_ct, payload_nonce, updated_at)
        VALUES ($1, $2, 'pending', 0, $3, $4, $5, $6)
        ON CONFLICT (idempotency_key) DO NOTHING
        RETURNING message_id
        """;

    // One key's enqueue and sent/failed transitions take this lock first, so they queue behind each other instead of taking the message,
    // outbound and mailbox row locks in crossing orders (a racing submission and a finishing send of the same key deadlocked, 40P01).
    private const string _keyLockSql = "SELECT pg_advisory_xact_lock(hashtextextended($1, 0))";

    private const string _existingSql = "SELECT message_id, status FROM mail_outbound WHERE idempotency_key = $1";

    private const string _claimSql = """
        UPDATE mail_outbound
        SET status = 'sending', attempts = attempts + 1, lease_until = $3, updated_at = $2
        WHERE idempotency_key = $1 AND attempts < $4
          AND ((status = 'pending' AND (next_attempt_at IS NULL OR next_attempt_at <= $2))
               OR (status = 'sending' AND lease_until <= $2))
        RETURNING message_id, attempts, payload_key_id, payload_ct, payload_nonce
        """;

    private const string _dueSql = """
        SELECT idempotency_key FROM mail_outbound
        WHERE (status = 'pending' AND (next_attempt_at IS NULL OR next_attempt_at <= $1))
           OR (status = 'sending' AND lease_until <= $1)
        ORDER BY COALESCE(next_attempt_at, created_at), created_at
        LIMIT $2
        """;

    private const string _sentRowSql = """
        UPDATE mail_outbound
        SET status = 'sent', backend_message_id = $2, lease_until = NULL, next_attempt_at = NULL, last_error = NULL, updated_at = $3
        WHERE idempotency_key = $1 AND status = 'sending'
        RETURNING message_id
        """;

    // The guard makes the Sent copy once-only: a repeat or a racing worker finds no queued row.
    private const string _sentMessageSql = """
        UPDATE mail_message SET state = 'sent', backend_id = $2, received_at = $3
        WHERE id = $1 AND state = 'queued'
        RETURNING mailbox_id
        """;

    // A Sent UID is taken when the mail is sent, so UIDs rise in sending order and the folder never shows a UID below one already seen.
    private const string _uidSql = """
        WITH next AS (
            UPDATE mail_mailbox SET imap_uidnext = imap_uidnext + 1 WHERE id = $2 RETURNING imap_uidnext - 1 AS uid)
        UPDATE mail_message SET imap_uid = (SELECT uid FROM next) WHERE id = $1
        """;

    private const string _retrySql = """
        UPDATE mail_outbound
        SET status = 'pending', next_attempt_at = $2, lease_until = NULL, last_error = $3,
            attempts = CASE WHEN $4 THEN GREATEST(attempts - 1, 0) ELSE attempts END, updated_at = $5
        WHERE idempotency_key = $1 AND status = 'sending'
        """;

    private const string _failRowSql = """
        UPDATE mail_outbound SET status = 'failed', lease_until = NULL, next_attempt_at = NULL, last_error = $2, updated_at = now()
        WHERE idempotency_key = $1 AND status IN ('pending', 'sending')
        RETURNING message_id
        """;

    private const string _failMessageSql = "UPDATE mail_message SET state = 'failed' WHERE id = $1 AND state = 'queued'";

    private const string _exhaustedSql = """
        UPDATE mail_outbound SET status = 'failed', lease_until = NULL, next_attempt_at = NULL, last_error = 'attempts_exhausted', updated_at = $2
        WHERE attempts >= $1 AND (status = 'pending' OR (status = 'sending' AND lease_until <= $2))
        RETURNING message_id
        """;

    private const string _countSql = """
        SELECT count(*) FILTER (WHERE status = 'pending'), count(*) FILTER (WHERE status = 'sending'), count(*) FILTER (WHERE status = 'failed')
        FROM mail_outbound
        """;

    /// <inheritdoc />
    public async Task<QueuedOutbound?> EnqueueAsync(OutboundToStore mail, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var sealerInUse = RequireSealer();
        var from = mail.Mail.From;
        var domain = from.Domain.ToLowerInvariant();
        var local = from.LocalPart.ToLowerInvariant();

        Guid mailbox;
        await using (var find = dataSource.CreateCommand(_mailboxSql))
        {
            find.Parameters.Add(new NpgsqlParameter<string> { TypedValue = domain });
            find.Parameters.Add(new NpgsqlParameter<string> { TypedValue = local });
            if (await find.ExecuteScalarAsync(ct).ConfigureAwait(false) is not Guid found)
            {
                return null;
            }

            mailbox = found;
        }

        var id = Guid.CreateVersion7();
        var body = await sealerInUse.SealAsync(mail.SentCopy, new ColumnSealContext("mail_message", "body", id.ToString("D"), PgMailDeliveryStore.BodyScope), ct).ConfigureAwait(false);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new OutboundPayload(domain, local, [.. mail.Mail.To], mail.Mail.Subject, mail.Mail.TextBody), OutboundPayloadJson.Default.OutboundPayload);
        var sealedPayload = await sealerInUse.SealAsync(payload, new ColumnSealContext("mail_outbound", "payload", mail.Mail.Key, PgMailDeliveryStore.BodyScope), ct).ConfigureAwait(false);

        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockKeyAsync(conn, tx, mail.Mail.Key, ct).ConfigureAwait(false);

        await using (var message = new NpgsqlCommand(_insertMessageSql, conn, tx))
        {
            message.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            message.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = mailbox });
            message.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mail.RfcMessageId });
            message.Parameters.Add(new NpgsqlParameter<string> { TypedValue = from.Address });
            message.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = body.KeyId });
            message.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = body.Ciphertext.ToArray() });
            message.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = body.Nonce.ToArray() });
            if (await message.ExecuteScalarAsync(ct).ConfigureAwait(false) is not Guid)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return await ExistingAsync(mail.Mail.Key, ct).ConfigureAwait(false);
            }
        }

        await using (var outbound = new NpgsqlCommand(_insertOutboundSql, conn, tx))
        {
            outbound.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mail.Mail.Key });
            outbound.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            outbound.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sealedPayload.KeyId });
            outbound.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedPayload.Ciphertext.ToArray() });
            outbound.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = sealedPayload.Nonce.ToArray() });
            outbound.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = mail.Now });
            if (await outbound.ExecuteScalarAsync(ct).ConfigureAwait(false) is not Guid)
            {
                // The key was stored first by a submission from another mailbox: nothing of this one stays.
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return await ExistingAsync(mail.Mail.Key, ct).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new QueuedOutbound(id, OutboundStatus.Pending, Duplicate: false);
    }

    /// <inheritdoc />
    public async Task<OutboundJob?> ClaimAsync(string key, DateTimeOffset now, TimeSpan lease, int maxAttempts, CancellationToken ct)
    {
        var sealerInUse = RequireSealer();
        Guid messageId;
        int attempt;
        SealedColumnValue? sealedPayload = null;
        await using (var cmd = dataSource.CreateCommand(_claimSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now + lease });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = maxAttempts });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            messageId = reader.GetGuid(0);
            attempt = reader.GetInt32(1);
            if (!reader.IsDBNull(3))
            {
                sealedPayload = new SealedColumnValue((byte[])reader.GetValue(3), (byte[])reader.GetValue(4), reader.GetGuid(2));
            }
        }

        try
        {
            if (sealedPayload is not { } sealedValue)
            {
                throw new JsonException("No payload.");
            }

            var plain = await sealerInUse.OpenAsync(sealedValue, new ColumnSealContext("mail_outbound", "payload", key, PgMailDeliveryStore.BodyScope), ct).ConfigureAwait(false);
            var payload = JsonSerializer.Deserialize(plain, OutboundPayloadJson.Default.OutboundPayload)
                ?? throw new JsonException("Empty payload.");
            return new OutboundJob(new OutboundMail(key, new MailboxRef(payload.Domain, payload.Local), payload.To, payload.Subject, payload.Text), messageId, attempt);
        }
        catch (Exception ex) when (ex is ColumnSealException or JsonException or ArgumentException)
        {
            // An unreadable payload can never be sent: it is failed visibly (health reports it), not retried until the attempts run out.
            await MarkFailedAsync(key, "payload_unreadable", ct).ConfigureAwait(false);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> DueKeysAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_dueSql);
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Max(1, limit) });
        var keys = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    /// <inheritdoc />
    public async Task MarkSentAsync(string key, string backendMessageId, DateTimeOffset now, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockKeyAsync(conn, tx, key, ct).ConfigureAwait(false);

        Guid messageId;
        await using (var row = new NpgsqlCommand(_sentRowSql, conn, tx))
        {
            row.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
            row.Parameters.Add(new NpgsqlParameter<string> { TypedValue = backendMessageId });
            row.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            if (await row.ExecuteScalarAsync(ct).ConfigureAwait(false) is not Guid id)
            {
                // Already sent (or failed): the Sent copy is written once, so a repeat changes nothing.
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return;
            }

            messageId = id;
        }

        Guid? mailbox = null;
        await using (var message = new NpgsqlCommand(_sentMessageSql, conn, tx))
        {
            message.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
            message.Parameters.Add(new NpgsqlParameter<string> { TypedValue = backendMessageId });
            message.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            if (await message.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid box)
            {
                mailbox = box;
            }
        }

        if (mailbox is { } owner)
        {
            await using var uid = new NpgsqlCommand(_uidSql, conn, tx);
            uid.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
            uid.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = owner });
            await uid.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task MarkRetryAsync(string key, DateTimeOffset nextAttemptAt, string reasonCode, bool refundAttempt, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_retrySql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = nextAttemptAt });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = Code(reasonCode) });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = refundAttempt });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = DateTimeOffset.UtcNow });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task MarkFailedAsync(string key, string reasonCode, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockKeyAsync(conn, tx, key, ct).ConfigureAwait(false);
        Guid? messageId = null;
        await using (var row = new NpgsqlCommand(_failRowSql, conn, tx))
        {
            row.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
            row.Parameters.Add(new NpgsqlParameter<string> { TypedValue = Code(reasonCode) });
            if (await row.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid id)
            {
                messageId = id;
            }
        }

        if (messageId is { } message)
        {
            await using var cmd = new NpgsqlCommand(_failMessageSql, conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = message });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> FailExhaustedAsync(int maxAttempts, DateTimeOffset now, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var ids = new List<Guid>();
        await using (var cmd = new NpgsqlCommand(_exhaustedSql, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = maxAttempts });
            cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        foreach (var id in ids)
        {
            await using var cmd = new NpgsqlCommand(_failMessageSql, conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return ids.Count;
    }

    /// <inheritdoc />
    public async Task<OutboundBacklog> CountAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_countSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new OutboundBacklog((int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2));
    }

    private async Task<QueuedOutbound?> ExistingAsync(string key, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_existingSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new QueuedOutbound(reader.GetGuid(0), ParseStatus(reader.GetString(1)), Duplicate: true)
            : throw new InvalidOperationException("The outbound message was neither stored nor found.");
    }

    private static async Task LockKeyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string key, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(_keyLockSql, conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private IColumnSealer RequireSealer() =>
        sealer ?? throw new InvalidOperationException("No column sealer is registered, so an outbound message cannot be sealed and is not stored.");

    private static string Code(string reason) => reason.Length <= 64 ? reason : reason[..64];

    private static OutboundStatus ParseStatus(string status) => status switch
    {
        "pending" => OutboundStatus.Pending,
        "sending" => OutboundStatus.Sending,
        "sent" => OutboundStatus.Sent,
        _ => OutboundStatus.Failed,
    };
}

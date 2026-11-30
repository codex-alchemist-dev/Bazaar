using Npgsql;

namespace Bazaar.Server.Mail.Delivery.Postgres;

/// <summary>
/// Postgres <see cref="IMailRequeueStore"/> over <c>mail_message</c> and <c>mail_outbound</c> (no migration). Lists carry metadata only and never
/// open a sealed column, so it needs no sealer. Each re-queue is one conditional statement (the outbound one a transaction), so two racing callers
/// re-queue a row once and the loser is told it is not eligible. Every statement is parameterised.
/// </summary>
public sealed class PgMailRequeueStore(NpgsqlDataSource dataSource) : IMailRequeueStore
{
    private const string _listHeldSql = """
        SELECT m.id, d.domain, x.local_part, COALESCE(m.received_at, m.created_at), m.triage_attempts, m.triage_last_attempt_at
        FROM mail_message m
        JOIN mail_mailbox x ON x.id = m.mailbox_id
        JOIN mail_domain d ON d.id = x.domain_id
        WHERE m.direction = 'inbound' AND m.state = 'held' AND m.triage_attempts >= $1
        ORDER BY COALESCE(m.received_at, m.created_at), m.id
        LIMIT $2
        """;

    private const string _requeueHeldSql = """
        UPDATE mail_message SET triage_attempts = 0, triage_last_attempt_at = NULL
        WHERE id = $1 AND direction = 'inbound' AND state = 'held' AND triage_attempts >= $2
        RETURNING id
        """;

    private const string _inboundExistsSql = "SELECT 1 FROM mail_message WHERE id = $1 AND direction = 'inbound'";

    private const string _listFailedSql = """
        SELECT o.message_id, d.domain, x.local_part, o.created_at, o.attempts, o.last_error, o.next_attempt_at
        FROM mail_outbound o
        JOIN mail_message m ON m.id = o.message_id
        JOIN mail_mailbox x ON x.id = m.mailbox_id
        JOIN mail_domain d ON d.id = x.domain_id
        WHERE o.status = 'failed'
        ORDER BY o.created_at, o.message_id
        LIMIT $1
        """;

    // last_error stays until the next attempt overwrites it; the idempotency key is untouched, so the send stays once-only.
    private const string _requeueOutboundSql = """
        UPDATE mail_outbound
        SET status = 'pending', attempts = 0, next_attempt_at = $2, lease_until = NULL, updated_at = $2
        WHERE message_id = $1 AND status = 'failed'
        RETURNING message_id
        """;

    private const string _requeueMessageSql = "UPDATE mail_message SET state = 'queued' WHERE id = $1 AND state = 'failed'";

    private const string _outboundExistsSql = "SELECT 1 FROM mail_outbound WHERE message_id = $1";

    /// <inheritdoc />
    public async Task<IReadOnlyList<ExhaustedHeldMail>> ListExhaustedHeldAsync(int maxAttempts, int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_listHeldSql);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = maxAttempts });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Max(1, limit) });
        var rows = new List<ExhaustedHeldMail>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new ExhaustedHeldMail(
                reader.GetGuid(0),
                new MailboxRef(reader.GetString(1).ToLowerInvariant(), reader.GetString(2).ToLowerInvariant()),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<RequeueOutcome> RequeueHeldAsync(Guid messageId, int maxAttempts, CancellationToken ct)
    {
        await using (var cmd = dataSource.CreateCommand(_requeueHeldSql))
        {
            cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = maxAttempts });
            if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid)
            {
                return RequeueOutcome.Requeued;
            }
        }

        return await ExistsAsync(_inboundExistsSql, messageId, ct).ConfigureAwait(false) ? RequeueOutcome.NotEligible : RequeueOutcome.NotFound;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FailedOutboundMail>> ListFailedOutboundAsync(int limit, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_listFailedSql);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = Math.Max(1, limit) });
        var rows = new List<FailedOutboundMail>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new FailedOutboundMail(
                reader.GetGuid(0),
                new MailboxRef(reader.GetString(1).ToLowerInvariant(), reader.GetString(2).ToLowerInvariant()),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<RequeueOutcome> RequeueOutboundAsync(Guid messageId, DateTimeOffset now, CancellationToken ct)
    {
        await using (var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
        {
            await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (var row = new NpgsqlCommand(_requeueOutboundSql, conn, tx))
            {
                row.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
                row.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
                if (await row.ExecuteScalarAsync(ct).ConfigureAwait(false) is Guid)
                {
                    await using var message = new NpgsqlCommand(_requeueMessageSql, conn, tx);
                    message.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = messageId });
                    await message.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    await tx.CommitAsync(ct).ConfigureAwait(false);
                    return RequeueOutcome.Requeued;
                }
            }

            await tx.RollbackAsync(ct).ConfigureAwait(false);
        }

        return await ExistsAsync(_outboundExistsSql, messageId, ct).ConfigureAwait(false) ? RequeueOutcome.NotEligible : RequeueOutcome.NotFound;
    }

    private async Task<bool> ExistsAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }
}

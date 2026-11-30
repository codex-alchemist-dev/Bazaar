using Npgsql;

namespace Bazaar.Server.Mail.BuiltIn.Identity.Postgres;

/// <summary>
/// SQL-first <see cref="IMailboxCredentialStore"/> over <c>mail_builtin_credential</c> (this module's migration
/// mail_builtin_identity/0001). Only the hash of a secret is stored. Every statement is parameterised. The cap check and the insert
/// run in one transaction under a per-mailbox advisory lock, so two concurrent issues cannot both pass the cap.
/// </summary>
public sealed class PgMailboxCredentialStore(NpgsqlDataSource dataSource) : IMailboxCredentialStore
{
    private const string _lockSql = "SELECT pg_advisory_xact_lock(hashtextextended($1, 0))";

    private const string _countSql = """
        SELECT count(*) FROM mail_builtin_credential
        WHERE domain = $1 AND local_part = $2 AND revoked_at IS NULL AND (expires_at IS NULL OR expires_at > $3)
        """;

    private const string _insertSql = """
        INSERT INTO mail_builtin_credential (id, domain, local_part, label, hash, created_at, expires_at)
        VALUES ($1, $2, $3, $4, $5, $6, $7)
        """;

    private const string _listActiveSql = """
        SELECT id, domain, local_part, label, hash, created_at, expires_at, revoked_at
        FROM mail_builtin_credential
        WHERE domain = $1 AND local_part = $2 AND revoked_at IS NULL AND (expires_at IS NULL OR expires_at > $3)
        ORDER BY created_at, id
        """;

    private const string _findSql = """
        SELECT id, domain, local_part, label, hash, created_at, expires_at, revoked_at
        FROM mail_builtin_credential WHERE id = $1
        """;

    private const string _revokeSql = "UPDATE mail_builtin_credential SET revoked_at = $2 WHERE id = $1 AND revoked_at IS NULL";

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(MailboxCredentialRecord record, int activeCap, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var domain = record.Mailbox.Domain.ToLowerInvariant();
        var local = record.Mailbox.LocalPart.ToLowerInvariant();

        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var gate = new NpgsqlCommand(_lockSql, connection, transaction))
        {
            gate.Parameters.Add(new NpgsqlParameter<string> { TypedValue = local + "@" + domain });
            await gate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var count = new NpgsqlCommand(_countSql, connection, transaction))
        {
            count.Parameters.Add(new NpgsqlParameter<string> { TypedValue = domain });
            count.Parameters.Add(new NpgsqlParameter<string> { TypedValue = local });
            count.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
            if ((long)(await count.ExecuteScalarAsync(ct).ConfigureAwait(false))! >= activeCap)
            {
                return false;
            }
        }

        await using (var insert = new NpgsqlCommand(_insertSql, connection, transaction))
        {
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = record.Id });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = domain });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = local });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = record.Label });
            insert.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = record.Hash });
            insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = record.CreatedAt });
            insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = record.ExpiresAt });
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MailboxCredentialRecord>> ListActiveAsync(MailboxRef mailbox, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_listActiveSql);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mailbox.Domain.ToLowerInvariant() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = mailbox.LocalPart.ToLowerInvariant() });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<MailboxCredentialRecord>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<MailboxCredentialRecord?> FindAsync(Guid credentialId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_findSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = credentialId });
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAsync(Guid credentialId, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_revokeSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = credentialId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = now });
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    private static MailboxCredentialRecord Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        new MailboxRef(reader.GetString(1), reader.GetString(2)),
        reader.GetString(3),
        reader.GetFieldValue<byte[]>(4),
        reader.GetFieldValue<DateTimeOffset>(5),
        reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
        reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7));
}

using System.Globalization;
using Bazaar.Server.Mail.Quarantine;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Mail.Postgres;

/// <summary>
/// <see cref="IMailQuarantineStore"/> over <c>mail_quarantine</c> (mail migration 0022). Metadata only: no subject, body or link is
/// written. A repeated Message-ID in the same mailbox is not added twice.
/// </summary>
public sealed class PostgresMailQuarantineStore(NpgsqlDataSource dataSource) : IMailQuarantineStore
{
    private const string _insertSql = """
        INSERT INTO mail_quarantine (id, domain, local_part, backend_id, rfc_message_id, sender_domain, reason_codes, auth_result, state, received_at)
        VALUES (@id, @domain, @local_part, @backend_id, @rfc_message_id, @sender_domain, @reason_codes, @auth_result, 'held', @received_at)
        ON CONFLICT DO NOTHING
        """;

    private const string _countSql = "SELECT count(*) FROM mail_quarantine WHERE state = 'held'";

    private const string _listSql = """
        SELECT id, domain, local_part, backend_id, rfc_message_id, sender_domain, reason_codes, auth_result, received_at
        FROM mail_quarantine WHERE state = 'held' ORDER BY received_at DESC, id DESC LIMIT @limit
        """;

    /// <inheritdoc />
    public async Task<bool> AddAsync(MailQuarantineEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var command = dataSource.CreateCommand(_insertSql);
        command.Parameters.AddWithValue("id", entry.Id);
        command.Parameters.AddWithValue("domain", entry.Mailbox.Domain.ToLowerInvariant());
        command.Parameters.AddWithValue("local_part", entry.Mailbox.LocalPart);
        command.Parameters.AddWithValue("backend_id", entry.BackendId);
        command.Parameters.Add(new NpgsqlParameter("rfc_message_id", NpgsqlDbType.Text) { Value = (object?)entry.RfcMessageId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("sender_domain", NpgsqlDbType.Text) { Value = (object?)entry.SenderDomain ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("reason_codes", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = entry.Reasons.Select(r => r.ToString()).ToArray() });
        command.Parameters.AddWithValue("auth_result", entry.AuthResult);
        command.Parameters.AddWithValue("received_at", entry.ReceivedAt.ToUniversalTime());
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    public async Task<int> CountHeldAsync(CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(_countSql);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MailQuarantineEntry>> ListHeldAsync(int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var command = dataSource.CreateCommand(_listSql);
        command.Parameters.AddWithValue("limit", limit);
        var rows = new List<MailQuarantineEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new MailQuarantineEntry(
                reader.GetGuid(0),
                new MailboxRef(reader.GetString(1), reader.GetString(2)),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                [.. reader.GetFieldValue<string[]>(6).Select(Enum.Parse<QuarantineReason>)],
                reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }

        return rows;
    }
}

using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.AuditView.Postgres;

/// <summary>
/// Reads <c>audit_log</c> (migration common/0004) for the audit viewer with a read-only SELECT, in sequence order (doc 48 section 5.4, doc 40).
/// The payload leaves the database as stored text, so an encrypted personal field stays ciphertext (doc 48 section 5.5). The viewer still
/// filters by scope itself, so this source never decides what a viewer may see. It never writes the chain.
/// </summary>
public sealed class PostgresAuditViewSource(NpgsqlDataSource dataSource) : IAuditViewSource
{
    private const string _sql =
        "SELECT seq, ts, actor, kind, payload::text FROM audit_log " +
        "WHERE seq > $1 AND ($2::bigint IS NULL OR seq <= $2) " +
        "AND ($3::timestamptz IS NULL OR ts >= $3) AND ($4::timestamptz IS NULL OR ts <= $4) " +
        "ORDER BY seq LIMIT $5";

    private readonly NpgsqlDataSource _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    public async Task<IReadOnlyList<AuditSourceRow>> ReadAsync(AuditSourceQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit < 1)
            throw new ArgumentOutOfRangeException(nameof(query), "The read limit must be at least 1.");

        await using var cmd = _dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = query.AfterSeq });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)query.ToSeq ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)query.From ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)query.To ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = query.Limit });

        var rows = new List<AuditSourceRow>(query.Limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new AuditSourceRow(
                reader.GetInt64(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4)));
        }

        return rows;
    }
}

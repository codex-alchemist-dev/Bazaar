using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Rollout.Postgres;

/// <summary>
/// Release records in PostgreSQL (migration <c>rollout_postgres/0001_release_record.sql</c>, doc 49 section 6). Saves are compare-and-set on
/// the revision, so two writers cannot both move a ring. Every database failure is reported as <see cref="IOException"/>, the seam's
/// contract, and carries no connection text.
/// </summary>
public sealed class PgRolloutStore(NpgsqlDataSource dataSource) : IRolloutStore
{
    internal const string Columns = "release_id, version, channel, ring, status, status_changed_at, halt_reason, rollout_json, halt_decision_json, halt_alerted, revision, rollback_pending";

    internal const string GetSql = "SELECT " + Columns + " FROM rollout_release WHERE release_id = $1";

    internal const string InsertSql =
        "INSERT INTO rollout_release (release_id, version, channel, ring, status, status_changed_at, halt_reason, rollout_json, halt_decision_json, halt_alerted, revision, rollback_pending) " +
        "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, 1, $11) ON CONFLICT (release_id) DO NOTHING";

    internal const string ReplaceSql =
        "UPDATE rollout_release SET ring = $2, status = $3, status_changed_at = $4, halt_reason = $5, rollout_json = $6, halt_decision_json = $7, " +
        "halt_alerted = $8, rollback_pending = $10, revision = revision + 1 WHERE release_id = $1 AND revision = $9";

    internal const string AttentionSql =
        "SELECT " + Columns + " FROM rollout_release WHERE status = 'rolling' OR (status = 'halted' AND (NOT halt_alerted OR rollback_pending)) ORDER BY status_changed_at, release_id LIMIT 500";

    internal const string ByVersionSql = "SELECT " + Columns + " FROM rollout_release WHERE version = $1 ORDER BY release_id";

    internal const string LatestCompleteSql =
        "SELECT " + Columns + " FROM rollout_release WHERE channel = $1 AND status = 'complete' AND release_id <> $2 ORDER BY status_changed_at DESC LIMIT 1";

    internal const string RecentSql = "SELECT " + Columns + " FROM rollout_release ORDER BY created_at DESC, release_id LIMIT $1";

    /// <inheritdoc />
    public async ValueTask<RolloutRecord?> GetAsync(string releaseId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(releaseId);
        IReadOnlyList<RolloutRecord> rows = await QueryAsync(GetSql, [Text(releaseId)], cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryInsertAsync(RolloutRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(InsertSql);
            Fill(cmd,
            [
                Text(record.ReleaseId), Text(record.Version), Text(record.Channel), Text(record.Ring), Text(record.Status),
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = record.StatusChangedAt.UtcDateTime },
                Text(record.HaltReason), Text(record.RolloutJson), Text(record.HaltDecisionJson),
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = record.HaltAlerted },
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = record.RollbackPending },
            ]);
            return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (Exception ex) when (ex is NpgsqlException or PostgresException)
        {
            throw new IOException("The release record could not be written.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryReplaceAsync(RolloutRecord record, long expectedRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(ReplaceSql);
            Fill(cmd,
            [
                Text(record.ReleaseId), Text(record.Ring), Text(record.Status),
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = record.StatusChangedAt.UtcDateTime },
                Text(record.HaltReason), Text(record.RolloutJson), Text(record.HaltDecisionJson),
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = record.HaltAlerted },
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = expectedRevision },
                new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Boolean, Value = record.RollbackPending },
            ]);
            return await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (Exception ex) when (ex is NpgsqlException or PostgresException)
        {
            throw new IOException("The release record could not be written.");
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RolloutRecord>> ListNeedingAttentionAsync(CancellationToken cancellationToken) =>
        await QueryAsync(AttentionSql, [], cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RolloutRecord>> ListByVersionAsync(string version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        return await QueryAsync(ByVersionSql, [Text(version)], cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<RolloutRecord?> GetLatestCompleteAsync(string channel, string excludeReleaseId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(excludeReleaseId);
        IReadOnlyList<RolloutRecord> rows = await QueryAsync(LatestCompleteSql, [Text(channel), Text(excludeReleaseId)], cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RolloutRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken) =>
        await QueryAsync(RecentSql, [new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = Math.Clamp(limit, 1, 500) }], cancellationToken).ConfigureAwait(false);

    private async ValueTask<IReadOnlyList<RolloutRecord>> QueryAsync(string sql, NpgsqlParameter[] parameters, CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlCommand cmd = dataSource.CreateCommand(sql);
            Fill(cmd, parameters);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            List<RolloutRecord> records = [];
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                records.Add(new RolloutRecord(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    new DateTimeOffset(reader.GetDateTime(5), TimeSpan.Zero),
                    reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.GetBoolean(9), reader.GetInt64(10), reader.GetBoolean(11)));
            }

            return records;
        }
        catch (Exception ex) when (ex is NpgsqlException or PostgresException)
        {
            throw new IOException("The release records could not be read.");
        }
    }

    private static void Fill(NpgsqlCommand cmd, NpgsqlParameter[] parameters)
    {
        foreach (NpgsqlParameter parameter in parameters)
        {
            cmd.Parameters.Add(parameter);
        }
    }

    private static NpgsqlParameter Text(string? value) => new() { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value ?? DBNull.Value };
}

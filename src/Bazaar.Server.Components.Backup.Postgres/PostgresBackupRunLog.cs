using Cdax.Backup;
using Npgsql;

namespace Bazaar.Server.Components.Backup.Postgres;

/// <summary>
/// The durable <see cref="Jobs.IBackupRunLog"/> over <c>backup_run</c> (migration <c>backup/0001_backup_run.sql</c>, doc 33 "Durable run log",
/// PROPOSED). <c>Record</c> is an upsert by run id, so a run written as Running is updated when it ends. <c>Recent</c> returns the newest
/// runs first. The port is synchronous (the job and the status card call it without a token), so each call blocks on one short statement.
/// A database error is not swallowed: a run that cannot be recorded must not look recorded.
/// </summary>
public sealed class PostgresBackupRunLog(NpgsqlDataSource dataSource) : Jobs.IBackupRunLog
{
    internal const string UpsertSql = """
        INSERT INTO backup_run (run_id, kind, state, started_at, finished_at, bytes, set_id, detail)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        ON CONFLICT (run_id) DO UPDATE
        SET kind = EXCLUDED.kind, state = EXCLUDED.state, started_at = EXCLUDED.started_at, finished_at = EXCLUDED.finished_at,
            bytes = EXCLUDED.bytes, set_id = EXCLUDED.set_id, detail = EXCLUDED.detail
        """;

    internal const string RecentSql = """
        SELECT run_id, kind, state, started_at, finished_at, bytes, set_id, detail
        FROM backup_run
        ORDER BY started_at DESC, run_id DESC
        LIMIT $1
        """;

    /// <inheritdoc />
    public void Record(BackupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        using var cmd = dataSource.CreateCommand(UpsertSql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = run.RunId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = run.Kind.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = run.State.ToString() });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = run.StartedAt });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = run.FinishedAt });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = run.Bytes });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = run.SetId });
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = run.Detail });
        cmd.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public IReadOnlyList<BackupRun> Recent(int count)
    {
        if (count <= 0)
            return [];

        using var cmd = dataSource.CreateCommand(RecentSql);
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = count });
        using var reader = cmd.ExecuteReader();
        var runs = new List<BackupRun>();
        while (reader.Read())
        {
            runs.Add(new BackupRun(
                reader.GetGuid(0),
                Enum.Parse<BackupKind>(reader.GetString(1)),
                Enum.Parse<BackupState>(reader.GetString(2)),
                reader.GetFieldValue<DateTimeOffset>(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return runs;
    }
}

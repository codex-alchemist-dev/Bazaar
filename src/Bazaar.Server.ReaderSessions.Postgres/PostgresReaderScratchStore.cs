using Npgsql;

namespace Bazaar.Server.ReaderSessions.Postgres;

/// <summary>Postgres <see cref="IReaderScratchStore"/> over <c>reader_scratch</c> (migration 0001). Purge deletes the items and leaves a tombstone.</summary>
public sealed class PostgresReaderScratchStore(NpgsqlDataSource dataSource) : IReaderScratchStore
{
    // A write is refused (zero rows) once the tombstone exists.
    private const string _put =
        "INSERT INTO reader_scratch (session_id, key, value) " +
        "SELECT $1::uuid, $2::text, $3::text WHERE NOT EXISTS (SELECT 1 FROM reader_scratch_purged WHERE session_id = $1::uuid) " +
        "ON CONFLICT (session_id, key) DO UPDATE SET value = EXCLUDED.value";
    private const string _get = "SELECT value FROM reader_scratch WHERE session_id = $1 AND key = $2";
    private const string _tombstone = "INSERT INTO reader_scratch_purged (session_id) VALUES ($1) ON CONFLICT DO NOTHING";
    private const string _delete = "DELETE FROM reader_scratch WHERE session_id = $1";

    /// <inheritdoc />
    public async Task PutAsync(Guid sessionId, string key, string value, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        await using var cmd = dataSource.CreateCommand(_put);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sessionId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = value });
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
        {
            throw new InvalidOperationException("The reader session has been purged.");
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetAsync(Guid sessionId, string key, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_get);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = sessionId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    /// <inheritdoc />
    public async Task PurgeAsync(Guid sessionId, CancellationToken ct)
    {
        await using var batch = dataSource.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(_tombstone) { Parameters = { new NpgsqlParameter<Guid> { TypedValue = sessionId } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand(_delete) { Parameters = { new NpgsqlParameter<Guid> { TypedValue = sessionId } } });
        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

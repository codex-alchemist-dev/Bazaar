using Bazaar.Server.StatusIncidents.Abstractions;
using Npgsql;

namespace Bazaar.Server.StatusIncidents.Postgres;

/// <summary><see cref="IStatusSnapshotStore"/> over <c>status_snapshot</c> and <c>status_sink_state</c> (doc 77 section 16).</summary>
public sealed class PostgresStatusSnapshotStore(NpgsqlDataSource dataSource) : IStatusSnapshotStore
{
    /// <inheritdoc />
    public async ValueTask SaveSnapshotAsync(SnapshotRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO status_snapshot (bundle_id, generated_at, valid_until, content_hash, signature) VALUES ($1, $2, $3, $4, $5) " +
            "ON CONFLICT (bundle_id) DO UPDATE SET generated_at = EXCLUDED.generated_at, valid_until = EXCLUDED.valid_until, " +
            "content_hash = EXCLUDED.content_hash, signature = EXCLUDED.signature");
        cmd.Parameters.AddWithValue(record.BundleId);
        cmd.Parameters.AddWithValue(StatusText.Utc(record.GeneratedAt));
        cmd.Parameters.AddWithValue(StatusText.Utc(record.ValidUntil));
        cmd.Parameters.AddWithValue(StatusText.HashBytes(record.ContentHash));
        cmd.Parameters.Add(new NpgsqlParameter<byte[]?> { TypedValue = record.Signature });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<SnapshotRecord?> LastSnapshotAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT bundle_id, generated_at, valid_until, content_hash, signature FROM status_snapshot ORDER BY generated_at DESC, bundle_id LIMIT 1");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SnapshotRecord(
            reader.GetGuid(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<DateTimeOffset>(2),
            StatusText.HashHex(reader.GetFieldValue<byte[]>(3)), reader.IsDBNull(4) ? null : reader.GetFieldValue<byte[]>(4));
    }

    /// <inheritdoc />
    public async ValueTask<SinkState?> GetSinkStateAsync(string sinkId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT sink_id, last_bundle, last_success_at, consecutive_failures, last_error_code FROM status_sink_state WHERE sink_id = $1");
        cmd.Parameters.AddWithValue(sinkId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SinkState(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    /// <inheritdoc />
    public async ValueTask SaveSinkStateAsync(SinkState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        await using var cmd = dataSource.CreateCommand(
            "INSERT INTO status_sink_state (sink_id, last_bundle, last_success_at, consecutive_failures, last_error_code) VALUES ($1, $2, $3, $4, $5) " +
            "ON CONFLICT (sink_id) DO UPDATE SET last_bundle = EXCLUDED.last_bundle, last_success_at = EXCLUDED.last_success_at, " +
            "consecutive_failures = EXCLUDED.consecutive_failures, last_error_code = EXCLUDED.last_error_code");
        cmd.Parameters.AddWithValue(state.SinkId);
        cmd.Parameters.Add(new NpgsqlParameter<Guid?> { TypedValue = state.LastBundle });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset?> { TypedValue = state.LastSuccessAt is { } at ? StatusText.Utc(at) : null });
        cmd.Parameters.AddWithValue(state.ConsecutiveFailures);
        cmd.Parameters.Add(new NpgsqlParameter<string?> { TypedValue = state.LastErrorCode });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

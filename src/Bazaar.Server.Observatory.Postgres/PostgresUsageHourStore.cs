using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Usage;
using Npgsql;
using NpgsqlTypes;

namespace Bazaar.Server.Observatory.Postgres;

/// <summary>The <c>usage_hour</c> rollup in Postgres (doc 23): written by the rollup job, read by the dashboard.</summary>
public sealed class PostgresUsageHourStore(NpgsqlDataSource dataSource) : IUsageHourStore, IUsageHourReader
{
    private const string _upsert =
        "INSERT INTO usage_hour (hour, agent_id, provider_id, model_id, identity, calls, input, cache_write_5m, cache_write_1h, cache_read, output, thinking, errors, estimated_calls, updated_at) " +
        "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, now()) " +
        "ON CONFLICT (hour, agent_id, provider_id, model_id, identity) DO UPDATE SET " +
        "calls = EXCLUDED.calls, input = EXCLUDED.input, cache_write_5m = EXCLUDED.cache_write_5m, cache_write_1h = EXCLUDED.cache_write_1h, " +
        "cache_read = EXCLUDED.cache_read, output = EXCLUDED.output, thinking = EXCLUDED.thinking, errors = EXCLUDED.errors, " +
        "estimated_calls = EXCLUDED.estimated_calls, updated_at = now()";

    /// <inheritdoc />
    public async ValueTask ReplaceWindowAsync(DateTimeOffset from, DateTimeOffset until, IReadOnlyList<UsageHourRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        await using var connection = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Rows in the window that the rebuild no longer produces (all their calls were soft deleted) go; the rest are upserted.
        await using (var delete = new NpgsqlCommand("DELETE FROM usage_hour WHERE hour >= $1 AND hour < $2", connection, tx))
        {
            delete.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = from.UtcDateTime });
            delete.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = until.UtcDateTime });
            await delete.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var row in rows)
        {
            await using var cmd = new NpgsqlCommand(_upsert, connection, tx);
            cmd.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = row.Hour.UtcDateTime });
            cmd.Parameters.AddWithValue(row.AgentId);
            cmd.Parameters.AddWithValue(row.ProviderId);
            cmd.Parameters.AddWithValue(row.ModelId);
            cmd.Parameters.AddWithValue(row.Identity == GatewayIdentity.Native ? "native" : "pooled");
            cmd.Parameters.AddWithValue(row.Calls);
            cmd.Parameters.AddWithValue(row.Tokens.Input);
            cmd.Parameters.AddWithValue(row.Tokens.CacheWrite5m);
            cmd.Parameters.AddWithValue(row.Tokens.CacheWrite1h);
            cmd.Parameters.AddWithValue(row.Tokens.CacheRead);
            cmd.Parameters.AddWithValue(row.Tokens.Output);
            cmd.Parameters.AddWithValue(row.Tokens.Thinking);
            cmd.Parameters.AddWithValue(row.ErrorCalls);
            cmd.Parameters.AddWithValue(row.EstimatedCalls);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<UsageHourRow>> ReadAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT hour, agent_id, provider_id, model_id, identity, calls, input, cache_write_5m, cache_write_1h, cache_read, output, thinking, errors, estimated_calls " +
            "FROM usage_hour WHERE hour >= $1 AND hour < $2 ORDER BY hour, agent_id, provider_id, model_id, identity");
        cmd.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = from.UtcDateTime });
        cmd.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = until.UtcDateTime });
        var rows = new List<UsageHourRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new UsageHourRow(
                r.GetFieldValue<DateTimeOffset>(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.GetString(4) == "native" ? GatewayIdentity.Native : GatewayIdentity.Pooled,
                r.GetInt32(5),
                new GatewayTokenUsage(r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt64(10), r.GetInt64(11)),
                r.GetInt32(12),
                r.GetInt32(13)));
        }

        return rows;
    }
}

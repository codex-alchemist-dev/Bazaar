using Bazaar.Server.GitHub.Ingress;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Ingress;

/// <summary>Postgres store over <c>github_delivery</c> (raw Npgsql, one shared data source).</summary>
public sealed class PgGitHubDeliveryStore(NpgsqlDataSource dataSource) : IGitHubDeliveryStore
{
    public async Task<bool> IsProcessedAsync(string source, string deliveryId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT 1 FROM github_delivery WHERE source = $1 AND delivery_id = $2 AND processed_at IS NOT NULL");
        cmd.Parameters.AddWithValue(source);
        cmd.Parameters.AddWithValue(deliveryId);
        return await cmd.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task MarkProcessedAsync(string source, string deliveryId, string eventName, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(
            """
            INSERT INTO github_delivery (source, delivery_id, event, received_at, processed_at)
            VALUES ($1, $2, $3, $4, $4)
            ON CONFLICT (source, delivery_id) DO UPDATE SET processed_at = COALESCE(github_delivery.processed_at, EXCLUDED.processed_at)
            """);
        cmd.Parameters.AddWithValue(source);
        cmd.Parameters.AddWithValue(deliveryId);
        cmd.Parameters.AddWithValue(eventName);
        cmd.Parameters.AddWithValue(now);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}

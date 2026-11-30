using Npgsql;

namespace Bazaar.Server.Identity.Postgres;

/// <summary>
/// Durable <see cref="IGitHubAppCredentialRows"/> over <c>credential</c> (common 0019). The partial unique index allows one active
/// row per (service, handle, scope), so replacement retires the live row and inserts the new one in one transaction.
/// </summary>
public sealed class PostgresGitHubAppCredentialRows(NpgsqlDataSource dataSource) : IGitHubAppCredentialRows
{
    private const string _getActive =
        "SELECT handle, ciphertext, nonce, dek_id FROM credential " +
        "WHERE service = 'github_app' AND kind = 'app_key' AND handle = $1 AND soul_id IS NULL AND status = 'active'";
    private const string _retire =
        "UPDATE credential SET status = 'rotated', rotated_at = $2 " +
        "WHERE service = 'github_app' AND kind = 'app_key' AND handle = $1 AND soul_id IS NULL AND status = 'active'";
    private const string _insert =
        "INSERT INTO credential (credential_id, soul_id, service, kind, handle, ciphertext, nonce, dek_id, tier, status, created_at) " +
        "VALUES ($1, NULL, 'github_app', 'app_key', $2, $3, $4, $5, 'sensitive', 'active', $6)";

    /// <inheritdoc />
    public async ValueTask<GitHubAppCredentialRow?> GetActiveAsync(string agentId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_getActive);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new GitHubAppCredentialRow(
            reader.GetString(0),
            reader.GetFieldValue<byte[]>(1),
            reader.GetFieldValue<byte[]>(2),
            reader.GetGuid(3));
    }

    /// <inheritdoc />
    public async ValueTask ReplaceActiveAsync(GitHubAppCredentialRow row, DateTimeOffset replacedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var retire = new NpgsqlCommand(_retire, connection))
        {
            retire.Transaction = tx;
            retire.Parameters.Add(new NpgsqlParameter<string> { TypedValue = row.AgentId });
            retire.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = replacedAt });
            await retire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var insert = new NpgsqlCommand(_insert, connection))
        {
            insert.Transaction = tx;
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = Guid.CreateVersion7() });
            insert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = row.AgentId });
            insert.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = row.Sealed });
            insert.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = row.Nonce });
            insert.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = row.DekId });
            insert.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = replacedAt });
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private const string _listActive =
        "SELECT handle FROM credential WHERE service = 'github_app' AND kind = 'app_key' AND soul_id IS NULL AND status = 'active' ORDER BY handle";
    private const string _markCopied =
        "UPDATE credential SET copied_at = $2 " +
        "WHERE service = 'github_app' AND kind = 'app_key' AND handle = $1 AND soul_id IS NULL AND status = 'active'";

    public async ValueTask<IReadOnlyList<string>> ListActiveAgentsAsync(CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_listActive);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var agents = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            agents.Add(reader.GetString(0));
        }

        return agents;
    }

    public async ValueTask MarkCopiedAsync(string agentId, DateTimeOffset copiedAt, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_markCopied);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = agentId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = copiedAt });
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

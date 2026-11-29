using Bazaar.Server.GitHub.Tools;
using Npgsql;

namespace Bazaar.Server.GitHub.Postgres.Tools;

/// <summary>Reads <c>github_app</c>; only a row with status <c>active</c> counts.</summary>
public sealed class PgGitHubAgentInstallations(NpgsqlDataSource dataSource) : IGitHubAgentInstallations
{
    private const string _sql = "SELECT installation_id FROM github_app WHERE agent_id = $1 AND status = 'active'";

    /// <inheritdoc />
    public async Task<long?> GetInstallationIdAsync(Guid agentId, CancellationToken cancellationToken)
    {
        try
        {
            await using var cmd = dataSource.CreateCommand(_sql);
            cmd.Parameters.AddWithValue(agentId);
            return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as long?;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return null;
        }
    }
}

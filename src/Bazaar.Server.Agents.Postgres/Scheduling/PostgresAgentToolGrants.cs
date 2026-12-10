using Bazaar.Server.Agents.Scheduling;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>
/// Reads and writes <c>agent_tool_grant</c> (migration <c>agent_turns/0002</c>). Writes are for the grant path that a Tier 2
/// approval drives (doc 07, "Promotion"); this class does not decide whether a change is approved.
/// </summary>
public sealed class PostgresAgentToolGrants(NpgsqlDataSource dataSource) : IAgentToolGrants, IAgentToolGrantWriter
{
    private readonly NpgsqlDataSource _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GrantedToolsAsync(Guid agentId, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand(
            "SELECT tool FROM agent_tool_grant WHERE agent_id = @agent AND revoked_at IS NULL ORDER BY tool");
        command.Parameters.AddWithValue("agent", agentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var tools = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tools.Add(reader.GetString(0));
        }

        return tools;
    }

    /// <summary>Grants a tool to an agent, or reactivates a revoked grant.</summary>
    public async Task GrantAsync(Guid agentId, string tool, string grantedBy, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(grantedBy);
        await using var command = _dataSource.CreateCommand(
            """
            INSERT INTO agent_tool_grant (agent_id, tool, granted_by) VALUES (@agent, @tool, @by)
            ON CONFLICT (agent_id, tool) DO UPDATE SET revoked_at = NULL, granted_by = EXCLUDED.granted_by, granted_at = now()
            """);
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("tool", tool);
        command.Parameters.AddWithValue("by", grantedBy);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Grants the given tools to every agent that is not retired and has no grant row at all (a revoked row counts as a row, so a
    /// revoke is never undone). Idempotent. Returns the number of rows written.
    /// </summary>
    public async Task<int> GrantDefaultsToUngrantedAsync(IReadOnlyList<string> tools, string grantedBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentException.ThrowIfNullOrWhiteSpace(grantedBy);
        if (tools.Count == 0)
            return 0;
        await using var command = _dataSource.CreateCommand(
            """
            INSERT INTO agent_tool_grant (agent_id, tool, granted_by)
            SELECT a.agent_id, t.tool, @by
            FROM agent AS a CROSS JOIN unnest(@tools) AS t(tool)
            WHERE a.state <> 'retired'
              AND NOT EXISTS (SELECT 1 FROM agent_tool_grant g WHERE g.agent_id = a.agent_id)
            ON CONFLICT (agent_id, tool) DO NOTHING
            """);
        command.Parameters.AddWithValue("by", grantedBy);
        command.Parameters.AddWithValue("tools", tools.ToArray());
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Revokes a grant. The row stays, so the history of the grant is kept.</summary>
    public async Task RevokeAsync(Guid agentId, string tool, CancellationToken cancellationToken)
    {
        await using var command = _dataSource.CreateCommand(
            "UPDATE agent_tool_grant SET revoked_at = now() WHERE agent_id = @agent AND tool = @tool AND revoked_at IS NULL");
        command.Parameters.AddWithValue("agent", agentId);
        command.Parameters.AddWithValue("tool", tool);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

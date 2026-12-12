using Bazaar.Server.Agents.Data;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>SQL-first access to the <c>agent</c> table (doc 06, "Lifecycle").</summary>
public sealed class AgentRepository(
    NpgsqlDataSource dataSource,
    IAgentLifecycleObserver? lifecycleObserver = null,
    IAgentHandleAssigner? handles = null) : IAgentStore, IAgentRoleWriter
{
    /// <summary>
    /// Creates an agent in <see cref="AgentState.Created"/>. Returns its id. With an <see cref="IAgentHandleAssigner"/>, the new
    /// agent also gets its default mention handle (a slug of <paramref name="name"/>); a name with no usable slug leaves it
    /// without one.
    /// </summary>
    /// <remarks>
    /// The handle is written after the agent row, not in one transaction. If that write throws, the agent exists without a
    /// handle: do not create it again; call <see cref="IAgentHandleAssigner.EnsureAgentHandleAsync"/> for the same id instead.
    /// </remarks>
    public async Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO agent (name, soul_version_id, state)
            VALUES (@name, @soul_version_id, 'created')
            RETURNING agent_id
            """);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("soul_version_id", AgentSql.Nullable(soulVersionId));
        var agentId = (Guid)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (handles is not null)
            await handles.EnsureAgentHandleAsync(agentId, name, ct).ConfigureAwait(false);
        return agentId;
    }

    /// <summary>Returns the id of every agent. Used by the default policy grant repair (doc 45, section 1.15).</summary>
    public async Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT agent_id FROM agent");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            ids.Add(reader.GetGuid(0));
        return ids;
    }

    public async Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT agent_id, name, soul_version_id, state, created_at FROM agent WHERE agent_id = @agent_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new AgentRecord(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            AgentSql.FromDb<AgentState>(reader.GetString(3)),
            reader.GetFieldValue<DateTimeOffset>(4));
    }

    /// <summary>
    /// Moves the agent from <paramref name="fromState"/> to <paramref name="toState"/> only if it is still in <paramref name="fromState"/>.
    /// Returns false when the state changed underneath the caller. Throws when the move is not in the lifecycle.
    /// </summary>
    public async Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default)
    {
        if (!AgentLifecycle.CanMove(fromState, toState))
            throw new InvalidOperationException($"An agent cannot move from {fromState} to {toState}.");

        await using var cmd = dataSource.CreateCommand("""
            UPDATE agent SET state = @to, updated_at = now()
            WHERE agent_id = @agent_id AND state = @from
            """);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("from", AgentSql.ToDb(fromState));
        cmd.Parameters.AddWithValue("to", AgentSql.ToDb(toState));
        var changed = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
        if (changed && toState == AgentState.Retired && lifecycleObserver is not null)
            await lifecycleObserver.AgentRetiredAsync(agentId, ct).ConfigureAwait(false);
        return changed;
    }

    /// <summary>One agent's id, name, free-text role and model label (each null when unset), or null when there is no such agent. Retired agents are included.</summary>
    public async Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand("SELECT agent_id, name, role, model FROM agent WHERE agent_id = @agent_id");
        cmd.Parameters.AddWithValue("agent_id", agentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new AgentListing(
                reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    public async Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default)
    {
        await using var cmd = dataSource.CreateCommand(
            "SELECT agent_id, name, role FROM agent WHERE state <> 'retired' ORDER BY name, agent_id");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var agents = new List<AgentListing>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            agents.Add(new AgentListing(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return agents;
    }

    /// <inheritdoc />
    public async Task<bool> SetRoleIfUnsetAsync(Guid agentId, string role, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        await using var cmd = dataSource.CreateCommand("UPDATE agent SET role = @role WHERE agent_id = @agent_id AND role IS NULL");
        cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }
}

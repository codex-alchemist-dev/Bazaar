using Bazaar.Server.Agents.Scheduling;
using Npgsql;

namespace Bazaar.Server.Agents.Postgres;

/// <summary>Reads the agent's last GC from its inbox rows (the agent id prefix of <c>inbox_item_gc_dedupe_idx</c> keeps this to one agent's rows).</summary>
public sealed class PostgresAgentLastGcSource(NpgsqlDataSource dataSource) : IAgentLastGcSource
{
    private const string _sql = "SELECT gc_id FROM inbox_item WHERE agent_id = $1 AND gc_id IS NOT NULL ORDER BY created_at DESC LIMIT 1";

    /// <inheritdoc />
    public async Task<Guid?> LastGcAsync(Guid agentId, CancellationToken cancellationToken)
    {
        await using var cmd = dataSource.CreateCommand(_sql);
        cmd.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = agentId });
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid gc ? gc : null;
    }
}

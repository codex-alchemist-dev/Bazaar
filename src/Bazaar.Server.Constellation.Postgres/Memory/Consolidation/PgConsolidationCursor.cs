using Bazaar.Server.Constellation.Memory.Consolidation;
using Npgsql;

namespace Bazaar.Server.Constellation.Memory;

/// <summary>The durable <see cref="IConsolidationCursor"/> over <c>constellation_memory_consolidation_cursor</c>.</summary>
public sealed class PgConsolidationCursor(NpgsqlDataSource dataSource) : IConsolidationCursor
{
    /// <inheritdoc />
    public async Task<string?> GetAsync(string agentId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        await using var cmd = dataSource.CreateCommand("SELECT last_episode_id FROM constellation_memory_consolidation_cursor WHERE agent_id = @agent");
        cmd.Parameters.AddWithValue("agent", agentId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    /// <inheritdoc />
    public async Task AdvanceAsync(string agentId, string episodeId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(agentId);
        ArgumentException.ThrowIfNullOrEmpty(episodeId);
        // COLLATE "C" so the comparison is byte order, the same as the ordinal order the reader uses, whatever the database collation is.
        await using var cmd = dataSource.CreateCommand("""
            INSERT INTO constellation_memory_consolidation_cursor (agent_id, last_episode_id)
            VALUES (@agent, @episode)
            ON CONFLICT (agent_id) DO UPDATE
               SET last_episode_id = EXCLUDED.last_episode_id, updated_at = now()
             WHERE EXCLUDED.last_episode_id COLLATE "C" > constellation_memory_consolidation_cursor.last_episode_id COLLATE "C"
            """);
        cmd.Parameters.AddWithValue("agent", agentId);
        cmd.Parameters.AddWithValue("episode", episodeId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

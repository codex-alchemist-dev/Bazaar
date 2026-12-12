using Bazaar.Server.VmEnvironment.Abstractions;
using Npgsql;

namespace Bazaar.Server.VmEnvironment.Postgres;

/// <summary>
/// SQL-first access to <c>vm_environment_waitlist</c> (this module's migration vm_environment/0001). Every statement is parameterised; the pass
/// count moves in one UPDATE so two workers cannot both take the last pass.
/// </summary>
public sealed class PostgresEnvironmentWaitlistStore(NpgsqlDataSource dataSource) : IEnvironmentWaitlistStore
{
    private const string _enqueueSql = """
        INSERT INTO vm_environment_waitlist (agent_id, passes, enqueued_at) VALUES (@agent_id, 0, now())
        ON CONFLICT (agent_id) DO UPDATE SET passes = 0
        """;

    private const string _listSql = "SELECT agent_id FROM vm_environment_waitlist ORDER BY enqueued_at, agent_id";

    // Removes the row when this pass is the last one allowed; otherwise adds one. Returns whether the agent keeps waiting.
    private const string _countSql = """
        WITH touched AS (
            UPDATE vm_environment_waitlist SET passes = passes + 1
            WHERE agent_id = @agent_id AND passes + 1 < @max_passes
            RETURNING agent_id),
        dropped AS (
            DELETE FROM vm_environment_waitlist
            WHERE agent_id = @agent_id AND passes + 1 >= @max_passes
            RETURNING agent_id)
        SELECT EXISTS (SELECT 1 FROM touched)
        """;

    private const string _removeSql = "DELETE FROM vm_environment_waitlist WHERE agent_id = @agent_id";

    /// <inheritdoc />
    public async Task EnqueueAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_enqueueSql);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_listSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            ids.Add(reader.GetGuid(0));
        return ids;
    }

    /// <inheritdoc />
    public async Task<bool> CountPassAsync(Guid agentId, int maxPasses, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_countSql);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        cmd.Parameters.AddWithValue("max_passes", maxPasses);
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? false);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(_removeSql);
        cmd.Parameters.AddWithValue("agent_id", agentId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

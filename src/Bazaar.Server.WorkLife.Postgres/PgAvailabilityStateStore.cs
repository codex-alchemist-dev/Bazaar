using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// The last known availability state per agent, in <c>availability</c> (docs/design/09, WP3), so a restart resumes from it. It writes
/// only the state: a capacity block on the same row (see <see cref="PgAgentCapacityStore"/>) is left as it is.
/// </summary>
public sealed class PgAvailabilityStateStore(NpgsqlDataSource dataSource) : IAvailabilityStateStore
{
    internal const string LoadSql = "SELECT state FROM availability WHERE agent_id = $1";

    internal const string SaveSql =
        "INSERT INTO availability (agent_id, state, reason, version, updated_at) VALUES ($1, $2, 'scheduler', 1, now()) " +
        "ON CONFLICT (agent_id) DO UPDATE SET state = EXCLUDED.state, reason = CASE WHEN availability.overlay IS NULL THEN 'scheduler' ELSE availability.reason END, " +
        "version = availability.version + 1, updated_at = now()";

    /// <inheritdoc />
    public async ValueTask<AvailabilityMachineState?> LoadAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(LoadSql);
        cmd.Parameters.AddWithValue(agentId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is string text ? WorkLifeRows.StateFromText(text) : null;
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(Guid agentId, AvailabilityMachineState state, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(SaveSql);
        cmd.Parameters.AddWithValue(agentId);
        cmd.Parameters.AddWithValue(WorkLifeRows.StateToText(state));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

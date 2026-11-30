using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// The provider-capacity block per agent, kept as the <c>throttled</c> overlay of the agent's <c>availability</c> row (docs/design/09,
/// "Quota signals"). A row that does not exist yet is created with the state the schedule gives right now, so a block never invents
/// an Off agent.
/// </summary>
public sealed class PgAgentCapacityStore(NpgsqlDataSource dataSource, TimeProvider? time = null) : IAgentCapacityStore
{
    internal const string BlockSql =
        "INSERT INTO availability (agent_id, state, overlay, until, reason, version, updated_at) VALUES ($1, $2, 'throttled', $3, $4, 1, now()) " +
        "ON CONFLICT (agent_id) DO UPDATE SET overlay = 'throttled', until = EXCLUDED.until, reason = EXCLUDED.reason, " +
        "version = availability.version + 1, updated_at = now()";

    internal const string ClearSql =
        "UPDATE availability SET overlay = NULL, until = NULL, reason = 'capacity restored', version = version + 1, updated_at = now() " +
        "WHERE agent_id = $1 AND overlay = 'throttled'";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async ValueTask BlockAsync(Guid agentId, DateTimeOffset until, string reason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var state = await CurrentScheduledStateAsync(agentId, ct).ConfigureAwait(false);
        await using var cmd = dataSource.CreateCommand(BlockSql);
        cmd.Parameters.AddWithValue(agentId);
        cmd.Parameters.AddWithValue(WorkLifeRows.StateToText(state));
        cmd.Parameters.AddWithValue(until.UtcDateTime);
        cmd.Parameters.AddWithValue(reason);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask ClearAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(ClearSql);
        cmd.Parameters.AddWithValue(agentId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<AvailabilityMachineState> CurrentScheduledStateAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand("SELECT tz, shifts::text, curfew::text, breaks::text FROM agent_schedule WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(agentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return AvailabilityMachineState.Off;
        }

        try
        {
            var (schedule, _) = WorkLifeRows.ReadSchedule(
                reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3));
            return ScheduleEvaluator.Evaluate(schedule, [], _time.GetUtcNow()).State == AvailabilityState.OnShift
                ? AvailabilityMachineState.OnShift
                : AvailabilityMachineState.Off;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return AvailabilityMachineState.Off;
        }
    }
}

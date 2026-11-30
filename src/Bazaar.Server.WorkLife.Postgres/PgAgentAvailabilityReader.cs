using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// Whether an agent may be woken, from its stored schedule and availability (docs/design/09; docs/design/06, "Lifecycle"). In order:
/// a provider capacity block that has not yet ended, then the machine state the shift scheduler stored, and, before the scheduler has
/// stored one, the schedule evaluated at the current instant. An agent with no schedule gets the default one first.
/// </summary>
public sealed class PgAgentAvailabilityReader(
    NpgsqlDataSource dataSource,
    IAgentScheduleProvisioner provisioner,
    TimeProvider? time = null) : IAgentAvailabilityReader
{
    internal const string ReadSql =
        "SELECT s.tz, s.shifts::text, s.curfew::text, s.breaks::text, a.state, a.overlay, a.until, a.reason " +
        "FROM agent_schedule AS s LEFT JOIN availability AS a ON a.agent_id = s.agent_id WHERE s.agent_id = $1";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async ValueTask<AgentWakeAvailability> GetAsync(Guid agentId, CancellationToken ct)
    {
        var row = await ReadRowAsync(agentId, ct).ConfigureAwait(false);
        if (row is null)
        {
            await provisioner.EnsureScheduleAsync(agentId, ct).ConfigureAwait(false);
            row = await ReadRowAsync(agentId, ct).ConfigureAwait(false);
        }

        if (row is null)
        {
            return AgentWakeAvailability.Resting("no schedule");
        }

        var now = _time.GetUtcNow();
        var r = row.Value;
        if (r.Overlay == "throttled" && r.Until is { } until && until > now)
        {
            return AgentWakeAvailability.Resting(r.Reason ?? "capacity blocked", until);
        }

        if (r.State is { } stored)
        {
            return WorkLifeRows.StateFromText(stored) switch
            {
                AvailabilityMachineState.OnShift => AgentWakeAvailability.Available,
                AvailabilityMachineState.Draining => AgentWakeAvailability.FinishingWork(),
                AvailabilityMachineState.Break => AgentWakeAvailability.Resting("on break"),
                AvailabilityMachineState.Vacation => AgentWakeAvailability.Resting("on vacation"),
                _ => AgentWakeAvailability.Resting("off shift"),
            };
        }

        try
        {
            var (schedule, _) = WorkLifeRows.ReadSchedule(r.Tz, r.Shifts, r.Curfew, r.Breaks);
            var window = ScheduleEvaluator.Evaluate(schedule, [], now);
            // NextChangeAt is the next boundary of any kind (a curfew edge too), not necessarily the next shift, so it is not a resume time.
            return window.State == AvailabilityState.OnShift ? AgentWakeAvailability.Available : AgentWakeAvailability.Resting("off shift");
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return AgentWakeAvailability.Resting("unreadable schedule");
        }
    }

    private async Task<Row?> ReadRowAsync(Guid agentId, CancellationToken ct)
    {
        await using var cmd = dataSource.CreateCommand(ReadSql);
        cmd.Parameters.AddWithValue(agentId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new Row(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    private readonly record struct Row(string Tz, string Shifts, string? Curfew, string Breaks, string? State, string? Overlay, DateTimeOffset? Until, string? Reason);
}

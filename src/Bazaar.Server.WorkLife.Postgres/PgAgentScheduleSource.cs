using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// The agents the shift scheduler drives, read from <c>agent_schedule</c> (docs/design/09, WP3), with the calendar events
/// that affect each agent (WP8: a vacation block puts the agent in VACATION) when the calendar module provides them. A row that cannot be read is logged and skipped, so one bad schedule never stops the others.
/// </summary>
public sealed class PgAgentScheduleSource(
    NpgsqlDataSource dataSource,
    ILogger<PgAgentScheduleSource>? logger = null,
    IAgentCalendarEvents? calendar = null,
    TimeProvider? time = null) : IAgentScheduleSource
{
    internal const string ListSql = "SELECT agent_id, tz, shifts::text, curfew::text, breaks::text FROM agent_schedule ORDER BY agent_id";

    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AgentShiftEntry>> ListAsync(CancellationToken ct)
    {
        var rows = await ReadRowsAsync(ct).ConfigureAwait(false);
        IReadOnlyDictionary<Guid, IReadOnlyList<CalendarEvent>> events = new Dictionary<Guid, IReadOnlyList<CalendarEvent>>();
        if (calendar is not null && rows.Count > 0)
        {
            try
            {
                events = await calendar.ListForAsync(rows.Select(r => r.AgentId).ToList(), (time ?? TimeProvider.System).GetUtcNow(), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // A calendar that cannot be read must not stop schedules: agents keep their shifts, and the next tick tries again.
                WorkLifeLog.CalendarUnreadable(_log, ex);
            }
        }

        return rows
            .Select(r => new AgentShiftEntry(r.AgentId, r.Schedule, events.TryGetValue(r.AgentId, out var e) ? e : [], r.Breaks))
            .ToList();
    }

    private async Task<List<(Guid AgentId, AgentSchedule Schedule, BreakPolicy? Breaks)>> ReadRowsAsync(CancellationToken ct)
    {
        var rows = new List<(Guid AgentId, AgentSchedule Schedule, BreakPolicy? Breaks)>();
        await using var cmd = dataSource.CreateCommand(ListSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var agentId = reader.GetGuid(0);
            try
            {
                var (schedule, breaks) = WorkLifeRows.ReadSchedule(
                    reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4));
                rows.Add((agentId, schedule, breaks));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                WorkLifeLog.BadSchedule(_log, ex, agentId);
            }
        }

        return rows;
    }
}

internal static partial class WorkLifeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored schedule of agent {AgentId} cannot be read, so the agent is not scheduled.")]
    public static partial void BadSchedule(ILogger logger, Exception exception, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The calendar events that affect availability cannot be read, so agents keep their shifts this tick.")]
    public static partial void CalendarUnreadable(ILogger logger, Exception exception);
}

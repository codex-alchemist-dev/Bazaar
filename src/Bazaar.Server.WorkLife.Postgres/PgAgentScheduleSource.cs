using Bazaar.Server.WorkLife.Scheduler.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>
/// The agents the shift scheduler drives, read from <c>agent_schedule</c> (docs/design/09, WP3). Calendar events are not read yet
/// (WP8), so every entry has none. A row that cannot be read is logged and skipped, so one bad schedule never stops the others.
/// </summary>
public sealed class PgAgentScheduleSource(NpgsqlDataSource dataSource, ILogger<PgAgentScheduleSource>? logger = null) : IAgentScheduleSource
{
    internal const string ListSql = "SELECT agent_id, tz, shifts::text, curfew::text, breaks::text FROM agent_schedule ORDER BY agent_id";

    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AgentShiftEntry>> ListAsync(CancellationToken ct)
    {
        var entries = new List<AgentShiftEntry>();
        await using var cmd = dataSource.CreateCommand(ListSql);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var agentId = reader.GetGuid(0);
            try
            {
                var (schedule, breaks) = WorkLifeRows.ReadSchedule(
                    reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4));
                entries.Add(new AgentShiftEntry(agentId, schedule, [], breaks));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                WorkLifeLog.BadSchedule(_log, ex, agentId);
            }
        }

        return entries;
    }
}

internal static partial class WorkLifeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored schedule of agent {AgentId} cannot be read, so the agent is not scheduled.")]
    public static partial void BadSchedule(ILogger logger, Exception exception, Guid agentId);
}

using Bazaar.Server.WorkLife;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.Calendar;

/// <summary>
/// Gives the shift scheduler the calendar rows that affect availability (docs/design/09 WP8, docs/design/24). A confirmed vacation block of an
/// agent, or a company-wide one, is what puts the agent in VACATION. Reads only; the calendar writes no availability.
/// </summary>
/// <remarks>
/// The read covers a window around <c>now</c> (<see cref="PastWindow"/> back, <see cref="FutureWindow"/> ahead), so a long vacation that
/// started before the window is still seen by its overlap and a block years away is not read each tick.
/// </remarks>
public sealed class CalendarAgentEvents(ICalendarEventStore store) : IAgentCalendarEvents
{
    /// <summary>How far back an overlapping row is looked for.</summary>
    public static readonly TimeSpan PastWindow = TimeSpan.FromDays(7);

    /// <summary>How far ahead rows are read.</summary>
    public static readonly TimeSpan FutureWindow = TimeSpan.FromDays(366);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<CalendarEvent>>> ListForAsync(
        IReadOnlyCollection<Guid> agentIds, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agentIds);
        var result = new Dictionary<Guid, IReadOnlyList<CalendarEvent>>();
        if (agentIds.Count == 0)
        {
            return result;
        }

        var rows = await store.ListOverlappingAsync(now - PastWindow, now + FutureWindow, null, ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return result;
        }

        var options = new EvaluationOptions();
        foreach (var agentId in agentIds)
        {
            var feed = CalendarAvailabilityFeed.ToAvailabilityEvents(rows, agentId, options);
            if (feed.Events.Count > 0)
            {
                result[agentId] = feed.Events;
            }
        }

        return result;
    }
}

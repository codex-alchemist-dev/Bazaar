using Bazaar.Server.WorkLife;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>A half-open span of instants.</summary>
internal readonly record struct Span(DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Length => End - Start;
}

/// <summary>
/// Expands a schedule into the spans on which the agent is on shift. It does not read the schedule itself: it walks the boundaries
/// that <see cref="ScheduleEvaluator"/> reports, so DST gaps and overlaps and shifts that cross midnight follow the calculator exactly.
/// </summary>
/// <remarks>
/// A shift is a maximal contiguous on-shift span, so a curfew inside a shift splits it into two. A span is clipped to the window, so a
/// shift that began before the window counts as one shift inside it. Calendar vacations are not subtracted: the scheduler does not read
/// them yet either (doc 09 WP8).
/// </remarks>
internal static class ShiftWindowExpander
{
    /// <summary>The ceiling of the calculator's look-ahead, used to step over a stretch with no boundary.</summary>
    private static readonly TimeSpan _step = TimeSpan.FromDays(8);

    public static IReadOnlyList<Span> OnShiftSpans(AgentSchedule schedule, DateTimeOffset from, DateTimeOffset until)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var spans = new List<Span>();
        var cursor = from;
        while (cursor < until)
        {
            var window = ScheduleEvaluator.Evaluate(schedule, [], cursor);
            var next = window.NextChangeAt ?? cursor + _step;
            if (next > until)
            {
                next = until;
            }

            if (window.State == AvailabilityState.OnShift)
            {
                if (spans.Count > 0 && spans[^1].End == cursor)
                {
                    spans[^1] = spans[^1] with { End = next };
                }
                else
                {
                    spans.Add(new Span(cursor, next));
                }
            }

            cursor = next;
        }

        return spans;
    }

    /// <summary>The fraction of the hour starting at <paramref name="hour"/> that lies inside <paramref name="spans"/>, from 0 to 1.</summary>
    public static decimal HourFractionInside(IReadOnlyList<Span> spans, DateTimeOffset hour)
    {
        var hourEnd = hour.AddHours(1);
        long ticks = 0;
        foreach (var span in spans)
        {
            var start = span.Start > hour ? span.Start : hour;
            var end = span.End < hourEnd ? span.End : hourEnd;
            if (end > start)
            {
                ticks += (end - start).Ticks;
            }
        }

        return (decimal)ticks / TimeSpan.TicksPerHour;
    }
}

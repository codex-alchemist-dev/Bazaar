using System.Globalization;
using System.Xml;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// Parses and advances wake schedules (doc 75 section 5.3, Schedules). Three kinds only, no cron. A missed wake never catches up in
/// a burst: after a wake the next occurrence is computed strictly after <c>now</c> (Resibo task-scheduler rule, "a missed run waits
/// for the next occurrence"). Pure: no I/O.
/// </summary>
public static class SleepSchedule
{
    /// <summary>The shortest interval accepted. A shorter one is a wake loop, not a schedule.</summary>
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(1);

    /// <summary>The first wake of a new row, or an error text when <paramref name="spec"/> does not parse.</summary>
    public static bool TryFirst(SleepScheduleKind kind, string spec, DateTimeOffset now, out DateTimeOffset first, out string? error)
    {
        first = default;
        error = null;
        try
        {
            first = kind switch
            {
                SleepScheduleKind.DailyAt => NextDaily(spec, now),
                SleepScheduleKind.Interval => now + ParseInterval(spec),
                SleepScheduleKind.Once => ParseInstant(spec),
                _ => throw new FormatException("unknown schedule kind."),
            };
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException or OverflowException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>The next wake after a wake at <paramref name="now"/>, or null when the row is finished (<see cref="SleepScheduleKind.Once"/>).</summary>
    public static DateTimeOffset? Next(SleepScheduleKind kind, string spec, DateTimeOffset now) => kind switch
    {
        SleepScheduleKind.DailyAt => NextDaily(spec, now),
        SleepScheduleKind.Interval => now + ParseInterval(spec),
        _ => null,
    };

    private static TimeSpan ParseInterval(string spec)
    {
        var interval = XmlConvert.ToTimeSpan(spec);
        return interval >= MinimumInterval ? interval : throw new FormatException("an interval is at least PT1M.");
    }

    private static DateTimeOffset ParseInstant(string spec) =>
        DateTimeOffset.Parse(spec, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal);

    /// <summary>Spec is <c>HH:mm</c> optionally followed by a space and a time zone id. UTC when absent.</summary>
    private static DateTimeOffset NextDaily(string spec, DateTimeOffset now)
    {
        var parts = spec.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !TimeOnly.TryParseExact(parts[0], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            throw new FormatException("a daily schedule is HH:mm, optionally followed by a time zone id.");
        }

        var zone = parts.Length == 2 ? TimeZoneInfo.FindSystemTimeZoneById(parts[1]) : TimeZoneInfo.Utc;
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        for (var day = 0; day < 3; day++)
        {
            var local = localNow.Date.AddDays(day) + time.ToTimeSpan();
            if (zone.IsInvalidTime(local))
            {
                local = local.AddHours(1); // The spring-forward gap: the wall time does not exist, so use the first one after it.
            }

            var instant = new DateTimeOffset(local, zone.GetUtcOffset(local));
            if (instant > now)
            {
                return instant;
            }
        }

        throw new FormatException("could not compute the next occurrence.");
    }
}

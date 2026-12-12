namespace Bazaar.Client.Motion.Avalonia.Tests;

/// <summary>Relative times in words (doc 101 section 1.1): the boundaries of each step.</summary>
public class RelativeTimeTests
{
    // Saturday 12 December 2026, 15:30 at UTC+1.
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 15, 30, 0, TimeSpan.FromHours(1));

    [Theory]
    [InlineData(0, "now")]
    [InlineData(59, "now")]
    [InlineData(-30, "now")]
    [InlineData(60, "1 min")]
    [InlineData((3 * 60) + 59, "3 min")]
    [InlineData((59 * 60) + 59, "59 min")]
    [InlineData(60 * 60, "1 h")]
    [InlineData((2 * 60 * 60) + 1, "2 h")]
    [InlineData((15 * 60 * 60) + (30 * 60), "15 h")]
    public void Within_today_it_counts_minutes_then_hours(int secondsAgo, string expected) =>
        Assert.Equal(expected, ThemeVisuals.RelativeTime(_now.AddSeconds(-secondsAgo), _now));

    [Fact]
    public void Just_before_midnight_is_yesterday_once_an_hour_has_passed()
    {
        var lateYesterday = new DateTimeOffset(2026, 12, 11, 23, 59, 0, TimeSpan.FromHours(1));
        Assert.Equal("yesterday", ThemeVisuals.RelativeTime(lateYesterday, _now));
        Assert.Equal("yesterday", ThemeVisuals.RelativeTime(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.FromHours(1)), _now));
        // Under an hour still counts minutes across midnight.
        var justAfterMidnight = new DateTimeOffset(2026, 12, 13, 0, 10, 0, TimeSpan.FromHours(1));
        Assert.Equal("20 min", ThemeVisuals.RelativeTime(new DateTimeOffset(2026, 12, 12, 23, 50, 0, TimeSpan.FromHours(1)), justAfterMidnight));
    }

    [Theory]
    [InlineData(2, "Thursday")]
    [InlineData(6, "Sunday")]
    [InlineData(7, "5 Dec")]
    [InlineData(40, "2 Nov")]
    [InlineData(345, "1 Jan")]
    [InlineData(346, "31 Dec 2025")]
    public void Older_days_take_the_weekday_then_the_date(int daysAgo, string expected) =>
        Assert.Equal(expected, ThemeVisuals.RelativeTime(_now.AddDays(-daysAgo), _now));

    [Fact]
    public void Calendar_days_are_counted_in_the_offset_of_now()
    {
        // 23:30 UTC on the 11th is 00:30 on the 12th at UTC+1: the same day there, so hours, not yesterday.
        var when = new DateTimeOffset(2026, 12, 11, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal("15 h", ThemeVisuals.RelativeTime(when, _now));
    }

    [Theory]
    [InlineData(5, "today")]
    [InlineData(9 * 60, "tomorrow")]
    [InlineData(3 * 24 * 60, "15 Dec")]
    [InlineData(30 * 24 * 60, "11 Jan 2027")]
    public void A_time_ahead_by_more_than_a_minute_reads_as_its_day_not_now(int minutesAhead, string expected) =>
        Assert.Equal(expected, ThemeVisuals.RelativeTime(_now.AddMinutes(minutesAhead), _now));
}

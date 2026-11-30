using Bazaar.Server.WorkLife;

namespace Bazaar.Server.WorkLife.Tests;

public sealed class ScheduleJsonCodecTests
{
    [Fact]
    public void A_weekday_range_expands_to_its_days()
    {
        var shift = ScheduleJsonCodec.ParseShift("""{"days":"Mon-Fri","start":"09:00","end":"17:00"}""");

        Assert.Equal(
            new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday },
            shift.Days.ToHashSet());
        Assert.Equal(new TimeOnly(9, 0), shift.LocalStart);
        Assert.Equal(new TimeOnly(17, 0), shift.LocalEnd);
    }

    [Fact]
    public void A_range_may_wrap_the_week_and_a_list_is_allowed()
    {
        var wrap = ScheduleJsonCodec.ParseShift("""{"days":"Sat-Mon","start":"22:00","end":"06:00"}""");
        var list = ScheduleJsonCodec.ParseShift("""{"days":"Mon,Wed,Fri","start":"09:00","end":"17:00"}""");

        Assert.Equal(new HashSet<DayOfWeek> { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday }, wrap.Days.ToHashSet());
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday], list.Days.Order());
    }

    [Fact]
    public void Shifts_round_trip_through_the_stored_array_form()
    {
        var shifts = ScheduleJsonCodec.ParseShifts("""[{"days":"Mon-Fri","start":"09:00","end":"17:00"},{"days":"Sat","start":"10:00","end":"12:00"}]""");

        var again = ScheduleJsonCodec.ParseShifts(ScheduleJsonCodec.ToJson(shifts));

        Assert.Equal(2, again.Count);
        Assert.Equal(shifts[0].Days.ToHashSet(), again[0].Days.ToHashSet());
        Assert.Equal(shifts[1].LocalEnd, again[1].LocalEnd);
    }

    [Theory]
    [InlineData("""{"days":"Mon-Fri","start":"9am","end":"17:00"}""")]
    [InlineData("""{"days":"Someday","start":"09:00","end":"17:00"}""")]
    [InlineData("""{"start":"09:00","end":"17:00"}""")]
    [InlineData("""{"days":"Mon","start":"09:00","end":"09:00"}""")]
    [InlineData("not json")]
    public void A_malformed_shift_is_a_format_error(string json) =>
        Assert.Throws<FormatException>(() => ScheduleJsonCodec.ParseShift(json));

    [Fact]
    public void A_curfew_parses_and_empty_or_null_means_none()
    {
        var curfew = ScheduleJsonCodec.ParseCurfew("""{"start":"23:00","end":"07:00"}""");

        Assert.Equal(new CurfewWindow(new TimeOnly(23, 0), new TimeOnly(7, 0)), curfew);
        Assert.Null(ScheduleJsonCodec.ParseCurfew("{}"));
        Assert.Null(ScheduleJsonCodec.ParseCurfew("null"));
        Assert.Null(ScheduleJsonCodec.ParseCurfew(null));
        Assert.Equal("null", ScheduleJsonCodec.ToJson((CurfewWindow?)null));
    }

    [Fact]
    public void Breaks_need_a_positive_window_and_length()
    {
        Assert.Equal((TimeSpan.FromHours(2), TimeSpan.FromMinutes(20)), ScheduleJsonCodec.ParseBreaks("""{"afterTokens":0,"windowHours":2,"lengthMin":20}"""));
        Assert.Null(ScheduleJsonCodec.ParseBreaks("{}"));
        Assert.Null(ScheduleJsonCodec.ParseBreaks("""{"windowHours":2,"lengthMin":0}"""));
        Assert.Null(ScheduleJsonCodec.ParseBreaks(null));
    }

    [Fact]
    public void The_zone_of_a_shift_object_is_read_when_present()
    {
        Assert.Equal("Asia/Manila", ScheduleJsonCodec.ReadTz("""{"tz":"Asia/Manila","days":"Mon","start":"09:00","end":"17:00"}"""));
        Assert.Null(ScheduleJsonCodec.ReadTz("""{"days":"Mon","start":"09:00","end":"17:00"}"""));
    }
}

using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat.Tests;

/// <summary>Author groups and date separators (docs/design/100 section 4, Messages; docs/design/27 timeline item 2).</summary>
public class ChatGroupingTests
{
    private static readonly Guid _ada = Guid.Parse("0196a6f0-0000-7000-8000-00000000000a");
    private static readonly Guid _charles = Guid.Parse("0196a6f0-0000-7000-8000-00000000000c");
    private static readonly TimeSpan _cet = TimeSpan.FromHours(1);
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 15, 0, 0, _cet); // a Wednesday

    private static ChatLine At(long n, Guid author, DateTimeOffset at, bool own = false) =>
        new(n, author, author == _ada ? "Ada" : "Charles [agent]", at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), "m" + n, false, own) { At = at };

    [Fact]
    public void Messages_within_the_window_share_one_header_and_a_later_one_opens_a_group()
    {
        var start = new DateTimeOffset(2026, 12, 9, 9, 0, 0, _cet);
        var shapes = ChatGrouping.Shape(
            [
                At(1, _ada, start),
                At(2, _ada, start.AddMinutes(2)),
                At(3, _ada, start.AddMinutes(7)), // exactly the window after the one before: still grouped
                At(4, _ada, start.AddMinutes(12).AddSeconds(1)), // just over the window
            ],
            _now);

        Assert.Equal([true, false, false, true], shapes.Select(s => s.StartsGroup));
        Assert.Equal("Today", shapes[0].DayLabel);
        Assert.All(shapes.Skip(1), s => Assert.Null(s.DayLabel));
    }

    [Fact]
    public void A_change_of_author_opens_a_group_even_inside_the_window()
    {
        var start = new DateTimeOffset(2026, 12, 9, 9, 0, 0, _cet);
        var shapes = ChatGrouping.Shape([At(1, _ada, start), At(2, _charles, start.AddSeconds(30)), At(3, _ada, start.AddMinutes(1))], _now);

        Assert.Equal([true, true, true], shapes.Select(s => s.StartsGroup));
    }

    [Fact]
    public void A_new_day_draws_a_separator_and_opens_a_group()
    {
        var late = new DateTimeOffset(2026, 12, 8, 23, 58, 0, _cet);
        var shapes = ChatGrouping.Shape([At(1, _ada, late), At(2, _ada, late.AddMinutes(3))], _now);

        Assert.Equal([true, true], shapes.Select(s => s.StartsGroup));
        Assert.Equal(["Yesterday", "Today"], shapes.Select(s => s.DayLabel));
    }

    [Fact]
    public void A_window_setting_is_honoured_and_a_clock_that_runs_backwards_opens_a_group()
    {
        var start = new DateTimeOffset(2026, 12, 9, 9, 0, 0, _cet);
        ChatLine[] lines = [At(1, _ada, start), At(2, _ada, start.AddMinutes(3)), At(3, _ada, start.AddMinutes(2))];

        Assert.Equal([true, true, true], ChatGrouping.Shape(lines, _now, TimeSpan.FromMinutes(1)).Select(s => s.StartsGroup));
        Assert.Equal([true, false, true], ChatGrouping.Shape(lines, _now).Select(s => s.StartsGroup));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChatGrouping.Shape(lines, _now, TimeSpan.FromMinutes(-1)));
    }

    [Fact]
    public void Lines_without_a_time_group_by_author_and_draw_no_separator()
    {
        ChatLine[] lines =
        [
            new(1, _ada, "Ada", "09:00", "a", false, false),
            new(2, _ada, "Ada", "09:01", "b", false, false),
            new(3, _charles, "Charles [agent]", "09:02", "c", false, false),
        ];

        var shapes = ChatGrouping.Shape(lines, _now);

        Assert.Equal([true, false, true], shapes.Select(s => s.StartsGroup));
        Assert.All(shapes, s => Assert.Null(s.DayLabel));
        Assert.Empty(ChatGrouping.Shape([], _now));
    }

    [Fact]
    public void A_line_without_a_time_between_two_on_one_day_does_not_repeat_the_separator()
    {
        var start = new DateTimeOffset(2026, 12, 9, 10, 0, 0, _cet);
        var shapes = ChatGrouping.Shape([At(1, _ada, start), new ChatLine(2, _ada, "Ada", "", "b", false, false), At(3, _ada, start.AddMinutes(1))], _now);

        Assert.Equal(["Today", null, null], shapes.Select(s => s.DayLabel));
        Assert.Equal([true, false, false], shapes.Select(s => s.StartsGroup));
    }

    [Theory]
    [InlineData(2026, 12, 9, "Today")]
    [InlineData(2026, 12, 8, "Yesterday")]
    [InlineData(2026, 12, 7, "Monday 7 Dec")]
    [InlineData(2025, 12, 31, "Wednesday 31 Dec 2025")]
    public void Day_labels_read_as_words(int year, int month, int day, string expected) =>
        Assert.Equal(expected, ChatGrouping.DayLabel(new DateTimeOffset(year, month, day, 10, 0, 0, _cet), _now));

    [Fact]
    public void Today_is_counted_in_the_message_zone_not_in_utc()
    {
        // 00:30 on the 10th in Berlin is still the 9th in UTC; "now" is 00:45 Berlin time on the 10th.
        var justAfterMidnight = new DateTimeOffset(2026, 12, 10, 0, 30, 0, _cet);
        var now = new DateTimeOffset(2026, 12, 9, 23, 45, 0, TimeSpan.Zero);

        Assert.Equal("Today", ChatGrouping.DayLabel(justAfterMidnight, now));
    }

    [Fact]
    public void The_timeline_gives_each_line_its_time_in_the_viewer_zone()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test+1", _cet, "test+1", "test+1");
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", zone);
        var ts = new DateTimeOffset(2026, 12, 9, 8, 15, 0, TimeSpan.Zero);
        timeline.Apply(new Bazaar.Contracts.Wire.WireGcMessage(Guid.NewGuid(), 1, 1, Guid.NewGuid(), _ada, "hi", ts, false, [], null));

        var line = Assert.Single(timeline.Lines());

        Assert.Equal(ts, line.At);
        Assert.Equal(_cet, line.At!.Value.Offset);
        Assert.Equal("09:15", line.Time);
        Assert.Equal("me", timeline.OwnName);
    }
}

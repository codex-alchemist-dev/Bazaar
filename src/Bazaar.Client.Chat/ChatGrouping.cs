using System.Globalization;
using Bazaar.Client.Chat.Abstractions;

namespace Bazaar.Client.Chat;

/// <summary>How one message row is drawn among its neighbours (docs/design/100 section 4, Messages).</summary>
/// <param name="StartsGroup">True when the row opens an author group and shows the header (avatar, name, badges, time).</param>
/// <param name="DayLabel">The date separator drawn above the row, such as "Today"; null when the row continues the day before it.</param>
public sealed record ChatRowShape(bool StartsGroup, string? DayLabel)
{
    /// <summary>A row that opens a group on a day already shown: the shape of a lone message.</summary>
    public static ChatRowShape Lone { get; } = new(true, null);
}

/// <summary>
/// Author groups and date separators for a chat (docs/design/100 section 4, Messages; docs/design/27 timeline item 2). Consecutive messages
/// by one author within the group window share one header; a new day draws a separator and always opens a group. Pure: no I/O, no clock.
/// </summary>
public static class ChatGrouping
{
    /// <summary>The default group window, setting <c>client.gc.group_window_min</c> (5 minutes, docs/design/27).</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The shape of each line, in order. A line opens a group when it is the first, starts a new day, has another author than the line
    /// before, or comes more than <paramref name="window"/> after it (or before it, for out-of-order clocks). A line with no time
    /// (<see cref="ChatLine.At"/> null) groups by author alone and draws no separator.
    /// </summary>
    /// <param name="lines">The lines, oldest first.</param>
    /// <param name="now">The reader's present time, for the "Today" and "Yesterday" labels.</param>
    /// <param name="window">The longest gap that still groups two messages; <see cref="DefaultWindow"/> when null.</param>
    public static IReadOnlyList<ChatRowShape> Shape(IReadOnlyList<ChatLine> lines, DateTimeOffset now, TimeSpan? window = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        TimeSpan limit = window ?? DefaultWindow;
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, TimeSpan.Zero, nameof(window));

        var shapes = new ChatRowShape[lines.Count];
        ChatLine? previous = null;
        DateOnly? shownDay = null;
        for (int i = 0; i < lines.Count; i++)
        {
            ChatLine line = lines[i];
            string? day = null;
            // Compared with the last day drawn, so a line with no time in between does not repeat the separator.
            if (line.At is { } at && DayOf(at) != shownDay)
            {
                day = DayLabel(at, now);
                shownDay = DayOf(at);
            }

            bool starts = previous is null
                || day is not null
                || previous.AuthorId != line.AuthorId
                || previous.Own != line.Own
                || (previous.At is { } p && line.At is { } a && (a - p < TimeSpan.Zero || a - p > limit));
            shapes[i] = new ChatRowShape(starts, day);
            previous = line;
        }

        return shapes;
    }

    /// <summary>
    /// The words of a date separator: "Today" and "Yesterday" counted in <paramref name="day"/>'s own offset, otherwise the weekday and
    /// date ("Monday 9 Dec"), with the year when it is not the current one ("Monday 9 Dec 2025"). Invariant culture.
    /// </summary>
    public static string DayLabel(DateTimeOffset day, DateTimeOffset now)
    {
        DateOnly date = DayOf(day);
        DateOnly today = DateOnly.FromDateTime(now.ToOffset(day.Offset).DateTime);
        if (date == today) return "Today";
        if (date == today.AddDays(-1)) return "Yesterday";
        return day.ToString(date.Year == today.Year ? "dddd d MMM" : "dddd d MMM yyyy", CultureInfo.InvariantCulture);
    }

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.DateTime);
}

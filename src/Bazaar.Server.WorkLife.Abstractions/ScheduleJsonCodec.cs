using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bazaar.Server.WorkLife;

/// <summary>
/// Reads and writes the JSON forms of the schedule model (docs/design/09, "Schedule model"): the <c>shifts</c>, <c>breaks</c> and
/// <c>curfew</c> columns of <c>agent_schedule</c>, and the <c>schedule.default_shift</c> and <c>schedule.default_curfew</c> settings.
/// Shifts look like <c>{"days":"Mon-Fri","start":"09:00","end":"17:00"}</c>; a day range may wrap the week (<c>Sat-Mon</c>) and a
/// list is allowed (<c>Mon,Wed,Fri</c>).
/// </summary>
public static class ScheduleJsonCodec
{
    private static readonly string[] _dayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// <summary>Parses a shift array. Throws <see cref="FormatException"/> with the reason for any malformed entry.</summary>
    public static IReadOnlyList<ShiftWindow> ParseShifts(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var node = ParseNode(json);
        var items = node switch
        {
            JsonArray array => array.ToList(),
            JsonObject => [node],
            _ => throw new FormatException("shifts must be an array of shift objects."),
        };

        var shifts = new List<ShiftWindow>(items.Count);
        foreach (var item in items)
        {
            shifts.Add(ParseShift(item as JsonObject ?? throw new FormatException("A shift must be an object.")));
        }

        return shifts;
    }

    /// <summary>Parses one shift object (the form <c>schedule.default_shift</c> holds). An optional <c>tz</c> member is ignored here.</summary>
    public static ShiftWindow ParseShift(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return ParseShift(ParseNode(json) as JsonObject ?? throw new FormatException("A shift must be an object."));
    }

    /// <summary>The IANA zone named by a <c>tz</c> member of a shift object, or null when it has none.</summary>
    public static string? ReadTz(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return ParseNode(json) is JsonObject o && o["tz"] is JsonValue v && v.TryGetValue<string>(out var tz) && !string.IsNullOrWhiteSpace(tz)
            ? tz
            : null;
    }

    /// <summary>Parses a curfew object, <c>{"start":"23:00","end":"07:00"}</c>. Null, empty and <c>"null"</c> mean no curfew.</summary>
    public static CurfewWindow? ParseCurfew(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        var node = ParseNode(json);
        if (node is null)
        {
            return null;
        }

        var o = node as JsonObject ?? throw new FormatException("curfew must be an object.");
        if (o.Count == 0)
        {
            return null;
        }

        try
        {
            return new CurfewWindow(ReadTime(o, "start"), ReadTime(o, "end"));
        }
        catch (ArgumentException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    /// <summary>
    /// Parses the <c>breaks</c> object. Returns null when it asks for no scheduled breaks: absent, empty, or a zero window or length.
    /// <c>afterTokens</c> is the token-driven break (doc 09, WP9) and is not read here.
    /// </summary>
    public static (TimeSpan Window, TimeSpan Length)? ParseBreaks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || ParseNode(json) is not JsonObject o)
        {
            return null;
        }

        var window = ReadNumber(o, "windowHours");
        var length = ReadNumber(o, "lengthMin");
        return window is > 0 && length is > 0 ? (TimeSpan.FromHours(window.Value), TimeSpan.FromMinutes(length.Value)) : null;
    }

    /// <summary>Serialises shifts to the stored array form.</summary>
    public static string ToJson(IEnumerable<ShiftWindow> shifts)
    {
        ArgumentNullException.ThrowIfNull(shifts);
        var array = new JsonArray();
        foreach (var shift in shifts)
        {
            array.Add((JsonNode?)new JsonObject
            {
                ["days"] = FormatDays(shift.Days),
                ["start"] = FormatTime(shift.LocalStart),
                ["end"] = FormatTime(shift.LocalEnd),
            });
        }

        return array.ToJsonString();
    }

    /// <summary>Serialises a curfew to the stored form, or the JSON <c>null</c> when there is none.</summary>
    public static string ToJson(CurfewWindow? curfew) =>
        curfew is null
            ? "null"
            : new JsonObject { ["start"] = FormatTime(curfew.LocalStart), ["end"] = FormatTime(curfew.LocalEnd) }.ToJsonString();

    private static ShiftWindow ParseShift(JsonObject o)
    {
        var days = o["days"] is JsonValue v && v.TryGetValue<string>(out var text)
            ? ParseDays(text)
            : throw new FormatException("A shift needs a days string such as \"Mon-Fri\".");
        try
        {
            return new ShiftWindow(days, ReadTime(o, "start"), ReadTime(o, "end"));
        }
        catch (ArgumentException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    private static HashSet<DayOfWeek> ParseDays(string text)
    {
        var days = new HashSet<DayOfWeek>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length is < 1 or > 2)
            {
                throw new FormatException($"'{part}' is not a day or a day range.");
            }

            var from = ParseDay(range[0]);
            var to = range.Length == 2 ? ParseDay(range[1]) : from;
            for (var d = from; ; d = (d + 1) % 7)
            {
                days.Add((DayOfWeek)d);
                if (d == to)
                {
                    break;
                }
            }
        }

        return days.Count > 0 ? days : throw new FormatException("A shift needs at least one day.");
    }

    private static int ParseDay(string name)
    {
        var index = Array.FindIndex(_dayNames, d => name.Length >= 3 && name.StartsWith(d, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : throw new FormatException($"'{name}' is not a day name (Mon, Tue, ...).");
    }

    private static string FormatDays(IReadOnlySet<DayOfWeek> days) =>
        string.Join(',', Enumerable.Range(0, 7).Select(i => (DayOfWeek)((i + 1) % 7)).Where(days.Contains).Select(d => _dayNames[(int)d]));

    private static string FormatTime(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static TimeOnly ReadTime(JsonObject o, string member) =>
        o[member] is JsonValue v && v.TryGetValue<string>(out var text)
        && TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new FormatException($"'{member}' must be a time such as \"09:00\".");

    private static double? ReadNumber(JsonObject o, string member) =>
        o[member] is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) ? n : null;

    private static JsonNode? ParseNode(string json)
    {
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The schedule JSON is not valid: " + ex.Message, ex);
        }
    }
}

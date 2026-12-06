using System.Globalization;

namespace Bazaar.Server.Alerts;

/// <summary>A daily UTC window, <c>HH:mm-HH:mm</c>; it may wrap midnight (22:00-06:00).</summary>
public sealed record AlertQuietWindow(TimeSpan Start, TimeSpan End)
{
    /// <summary>Parses the setting text. <c>off</c> (or empty) gives a null window and no error.</summary>
    public static bool TryParse(string? text, out AlertQuietWindow? window)
    {
        window = null;
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, "off", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var parts = text.Split('-');
        if (parts.Length != 2
            || !TimeSpan.TryParseExact(parts[0], "hh\\:mm", CultureInfo.InvariantCulture, out var start)
            || !TimeSpan.TryParseExact(parts[1], "hh\\:mm", CultureInfo.InvariantCulture, out var end)
            || start == end)
        {
            return false;
        }

        window = new AlertQuietWindow(start, end);
        return true;
    }

    /// <summary>True when the UTC time of day falls inside the window.</summary>
    public bool Contains(DateTimeOffset at)
    {
        var t = at.UtcDateTime.TimeOfDay;
        return Start < End ? t >= Start && t < End : t >= Start || t < End;
    }
}

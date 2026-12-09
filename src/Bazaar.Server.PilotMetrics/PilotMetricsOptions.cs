using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// Pilot metrics settings (<c>Bazaar:PilotMetrics:*</c>). The defaults are safe: a two-week window, a 90-day ceiling and a cap on the
/// votes read per report. Invalid values are refused at start, never clamped silently.
/// </summary>
public sealed record PilotMetricsOptions
{
    /// <summary><c>DefaultWindowDays</c>: the window when the request names none. 1 to <see cref="MaxWindowDays"/>.</summary>
    public int DefaultWindowDays { get; init; } = 14;

    /// <summary><c>MaxWindowDays</c>: the longest window a request may ask for. 1 to 366.</summary>
    public int MaxWindowDays { get; init; } = 90;

    /// <summary><c>MaxVotes</c>: votes read for the flip metric per report. 1 to 100000.</summary>
    public int MaxVotes { get; init; } = 2000;

    /// <summary>Reads and validates the section.</summary>
    /// <exception cref="InvalidOperationException">A value is not an integer in range.</exception>
    public static PilotMetricsOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("Bazaar:PilotMetrics");
        var defaults = new PilotMetricsOptions();
        var options = new PilotMetricsOptions
        {
            DefaultWindowDays = ReadInt(section, "DefaultWindowDays", defaults.DefaultWindowDays, 1, 366),
            MaxWindowDays = ReadInt(section, "MaxWindowDays", defaults.MaxWindowDays, 1, 366),
            MaxVotes = ReadInt(section, "MaxVotes", defaults.MaxVotes, 1, 100_000),
        };
        if (options.DefaultWindowDays > options.MaxWindowDays)
        {
            throw new InvalidOperationException("Bazaar:PilotMetrics:DefaultWindowDays must not exceed MaxWindowDays.");
        }

        return options;
    }

    private static int ReadInt(IConfigurationSection section, string key, int fallback, int min, int max)
    {
        var text = section[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (!int.TryParse(text, out var value) || value < min || value > max)
        {
            throw new InvalidOperationException($"Bazaar:PilotMetrics:{key} must be an integer from {min} to {max}.");
        }

        return value;
    }
}

using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Identity.Kek.Generations;

/// <summary>
/// The schedule of the two generation jobs (doc 14, "Retired generation cleanup and the re-wrap pass", PROPOSED):
/// <c>Bazaar:Identity:Kek:CleanupIntervalHours</c>, default 24, <c>0</c> switches both jobs off. A value that is not a whole number from 0 to
/// 8760 fails the start rather than guessing.
/// </summary>
public sealed record KekGenerationJobOptions(int IntervalHours)
{
    /// <summary>The setting key.</summary>
    public const string IntervalHoursKey = "Bazaar:Identity:Kek:CleanupIntervalHours";

    /// <summary>The shipped default.</summary>
    public const int DefaultIntervalHours = 24;

    /// <summary>The longest interval an operator may set (one year).</summary>
    public const int MaxIntervalHours = 8760;

    /// <summary>The shipped defaults.</summary>
    public static KekGenerationJobOptions Default { get; } = new(DefaultIntervalHours);

    /// <summary>True when the jobs are scheduled.</summary>
    public bool Enabled => IntervalHours > 0;

    /// <summary>The recurrence of both jobs.</summary>
    public TimeSpan Interval => TimeSpan.FromHours(IntervalHours);

    /// <summary>Reads the setting; a blank value is the default.</summary>
    public static KekGenerationJobOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[IntervalHoursKey];
        if (string.IsNullOrWhiteSpace(text))
        {
            return Default;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || hours > MaxIntervalHours)
        {
            throw new InvalidOperationException($"{IntervalHoursKey} '{text}' must be a whole number of hours from 0 (off) to {MaxIntervalHours}.");
        }

        return new KekGenerationJobOptions(hours);
    }
}

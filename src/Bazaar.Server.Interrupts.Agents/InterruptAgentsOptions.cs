namespace Bazaar.Server.Interrupts.Agents;

/// <summary>Operator settings for the interrupt and turn glue (config section <c>Bazaar:Interrupts</c>). Safe defaults ship.</summary>
public sealed record InterruptAgentsOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Interrupts";

    /// <summary>Seconds between sweeps for suspended turns that were never resumed. 5 to 3600; default 30.</summary>
    public int ResumeSweepSeconds { get; init; } = 30;

    /// <summary>Reads the options from configuration; an absent or out-of-range value keeps the default.</summary>
    public static InterruptAgentsOptions From(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var seconds = int.TryParse(configuration[$"{SectionName}:ResumeSweepSeconds"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)
            && v is >= 5 and <= 3600 ? v : new InterruptAgentsOptions().ResumeSweepSeconds;
        return new InterruptAgentsOptions { ResumeSweepSeconds = seconds };
    }
}

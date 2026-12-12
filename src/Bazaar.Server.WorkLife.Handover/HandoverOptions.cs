using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>
/// Install options of the handover module (docs/design/09, "Handover note and daily plan"), bound from <c>Bazaar:WorkLifeHandover</c>.
/// They are options, not settings-table rows (the settings-doc gate: no row for a key that is not registered).
/// </summary>
public sealed record HandoverOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:WorkLifeHandover";

    /// <summary>Most cards a note or plan lists before it says "and N more".</summary>
    public const int DefaultMaxCards = 20;

    /// <summary>Default minutes the drain waits for the wrap-up turn.</summary>
    public const int DefaultWrapUpMaxMinutes = 10;

    /// <summary>Drain ticks the note is tried for before the drain completes without it.</summary>
    public const int MaxDrainAttempts = 3;

    /// <summary>False turns the module off: the drain gate and the sink pass straight through.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Most cards listed per message. At least 1.</summary>
    public int MaxCards { get; init; } = DefaultMaxCards;

    /// <summary>True (the default) runs one model wrap-up turn before an agent with open cards rests (doc 09, "Home GC and wrap-up turn").</summary>
    public bool WrapUpEnabled { get; init; } = true;

    /// <summary>Minutes the drain waits for the wrap-up turn before it gives up and completes. At least 1.</summary>
    public int WrapUpMaxMinutes { get; init; } = DefaultWrapUpMaxMinutes;

    /// <summary>The longest the drain waits for the wrap-up turn.</summary>
    public TimeSpan WrapUpMax => TimeSpan.FromMinutes(Math.Max(1, WrapUpMaxMinutes));

    /// <summary>Reads the options; a bad value falls back to the default.</summary>
    public static HandoverOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var max = int.TryParse(section["MaxCards"], out var m) && m >= 1 ? m : DefaultMaxCards;
        return new HandoverOptions
        {
            Enabled = !bool.TryParse(section["Enabled"], out var enabled) || enabled,
            MaxCards = max,
            WrapUpEnabled = !bool.TryParse(section["WrapUpEnabled"], out var wrap) || wrap,
            WrapUpMaxMinutes = int.TryParse(section["WrapUpMaxMinutes"], out var minutes) && minutes >= 1 ? minutes : DefaultWrapUpMaxMinutes,
        };
    }
}

namespace Bazaar.Server.VmMounts.Recovery;

/// <summary>Settings of mount recovery (doc 16, "Mount recovery and leaked-mount health"). Section <c>Bazaar:VmMounts:Recovery</c>.</summary>
public sealed class MountRecoveryOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:VmMounts:Recovery";

    /// <summary>The shortest interval accepted; a smaller value keeps the default.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(5);

    /// <summary>Whether the recovery service runs. The leak probe runs either way.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Time between passes after the startup pass.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Detaches one pass may start; the rest wait for the next pass.</summary>
    public int MaxDetachesPerPass { get; init; } = 50;

    /// <summary>Reads the options from the section. A missing, unreadable or out-of-range value keeps its default.</summary>
    public static MountRecoveryOptions From(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var s = configuration.GetSection(SectionName);
        var d = new MountRecoveryOptions();
        return new MountRecoveryOptions
        {
            Enabled = bool.TryParse(s["Enabled"], out var e) ? e : d.Enabled,
            Interval = TryTime(s["Interval"], out var i) && i >= MinInterval ? i : d.Interval,
            MaxDetachesPerPass = int.TryParse(s["MaxDetachesPerPass"], out var m) && m > 0 ? m : d.MaxDetachesPerPass,
        };
    }

    private static bool TryTime(string? text, out TimeSpan value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            // A bare integer is whole seconds ("30" is not 30 days, as TimeSpan.Parse reads it).
            value = seconds is > 0 and < 86_400 ? TimeSpan.FromSeconds(seconds) : default;
            return value > TimeSpan.Zero;
        }

        return TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out value);
    }
}

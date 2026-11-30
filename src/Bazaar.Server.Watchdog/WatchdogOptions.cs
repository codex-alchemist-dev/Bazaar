using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The operator's watchdog timing (doc 75 section 5.11). Safe defaults; a value that breaks the floor (timeout at least twice the
/// kick interval) is rejected at start, so a typo never loosens a limit.
/// </summary>
public sealed record WatchdogOptions
{
    /// <summary>Seconds between kicks, install default.</summary>
    public int KickIntervalSeconds { get; init; } = WatchdogSettingNames.DefaultKickIntervalSeconds;

    /// <summary>Seconds of silence before silent, install default.</summary>
    public int TimeoutSeconds { get; init; } = WatchdogSettingNames.DefaultTimeoutSeconds;

    /// <summary>Seconds between detector passes.</summary>
    public int CheckIntervalSeconds { get; init; } = WatchdogSettingNames.DefaultCheckIntervalSeconds;

    /// <summary>Seconds a new or resumed instance has for its first kick.</summary>
    public int StartupGraceSeconds { get; init; } = WatchdogSettingNames.DefaultStartupGraceSeconds;

    /// <summary>Per-service timeout overrides (<c>watchdog.timeout_seconds.&lt;service&gt;</c>), subject to the same floor.</summary>
    public IReadOnlyDictionary<string, int> ServiceTimeoutSeconds { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>The first problem with these options, or null.</summary>
    public string? Validate()
    {
        if (KickIntervalSeconds < 1)
        {
            return "kick interval must be at least 1 second.";
        }

        if (CheckIntervalSeconds < 1)
        {
            return "check interval must be at least 1 second.";
        }

        if (StartupGraceSeconds < 0)
        {
            return "startup grace may not be negative.";
        }

        if (TimeoutSeconds < Floor(KickIntervalSeconds))
        {
            return $"timeout must be at least {WatchdogSettingNames.TimeoutFloorFactor}x the kick interval ({Floor(KickIntervalSeconds)} s).";
        }

        foreach (var (service, timeout) in ServiceTimeoutSeconds)
        {
            if (timeout < Floor(KickIntervalSeconds))
            {
                return $"timeout for '{service}' must be at least {WatchdogSettingNames.TimeoutFloorFactor}x the kick interval.";
            }
        }

        return null;
    }

    /// <summary>The effective (interval, timeout) of a service. Throws <see cref="ArgumentException"/> when the descriptor breaks the floor.</summary>
    public (int KickInterval, int Timeout) Resolve(WatchedServiceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var interval = descriptor.KickIntervalSeconds ?? KickIntervalSeconds;
        var timeout = descriptor.TimeoutSeconds
            ?? (ServiceTimeoutSeconds.TryGetValue(descriptor.ServiceId, out var perService) ? perService : TimeoutSeconds);
        if (interval < 1)
        {
            throw new ArgumentException("The kick interval must be at least 1 second.", nameof(descriptor));
        }

        if (timeout < Floor(interval))
        {
            throw new ArgumentException(
                $"The timeout of '{descriptor.ServiceId}' must be at least {WatchdogSettingNames.TimeoutFloorFactor}x its kick interval.", nameof(descriptor));
        }

        return (interval, timeout);
    }

    /// <summary>Reads <c>Bazaar:Watchdog</c>. Absent keys keep the defaults; an invalid or unparsable value throws.</summary>
    public static WatchdogOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(WatchdogSettingNames.SectionName);
        var options = new WatchdogOptions
        {
            KickIntervalSeconds = Read(section, "KickIntervalSeconds", WatchdogSettingNames.DefaultKickIntervalSeconds),
            TimeoutSeconds = Read(section, "TimeoutSeconds", WatchdogSettingNames.DefaultTimeoutSeconds),
            CheckIntervalSeconds = Read(section, "CheckIntervalSeconds", WatchdogSettingNames.DefaultCheckIntervalSeconds),
            StartupGraceSeconds = Read(section, "StartupGraceSeconds", WatchdogSettingNames.DefaultStartupGraceSeconds),
            ServiceTimeoutSeconds = section.GetSection("ServiceTimeoutSeconds").GetChildren()
                .ToDictionary(c => c.Key, c => Read(section.GetSection("ServiceTimeoutSeconds"), c.Key, 0), StringComparer.Ordinal),
        };
        return options.Validate() is { } problem
            ? throw new InvalidOperationException($"{WatchdogSettingNames.SectionName}: {problem}")
            : options;
    }

    private static int Read(IConfigurationSection section, string key, int fallback)
    {
        if (section[key] is not { Length: > 0 } text)
        {
            return fallback;
        }

        return int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"{WatchdogSettingNames.SectionName}:{key} must be a whole number.");
    }

    private static int Floor(int interval) => interval * WatchdogSettingNames.TimeoutFloorFactor;
}

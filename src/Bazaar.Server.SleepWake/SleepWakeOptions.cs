using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// The operator's sleep/wake settings (doc 75 section 5.11), read from <c>Bazaar:SleepWake</c>. Safe defaults: disabled, 30 second
/// drain and wake, two wake retries, twelve wakes an hour. A value that does not parse or breaks a floor fails at start, so a typo
/// never loosens a limit.
/// </summary>
public sealed record SleepWakeOptions
{
    /// <summary>Off until the operator opts in, so an install behaves exactly as before.</summary>
    public bool Enabled { get; init; }

    /// <summary>Seconds a draining service has for in-flight work.</summary>
    public int DrainTimeoutSeconds { get; init; } = SleepWakeSettingNames.DefaultDrainTimeoutSeconds;

    /// <summary>Seconds a wake has to become ready.</summary>
    public int WakeTimeoutSeconds { get; init; } = SleepWakeSettingNames.DefaultWakeTimeoutSeconds;

    /// <summary>Automatic retries after a failed wake.</summary>
    public int WakeRetryMax { get; init; } = SleepWakeSettingNames.DefaultWakeRetryMax;

    /// <summary>Wakes in an hour before a service is pinned awake.</summary>
    public int MaxWakesPerHour { get; init; } = SleepWakeSettingNames.DefaultMaxWakesPerHour;

    /// <summary>Seconds between idle and schedule checks.</summary>
    public int ScheduleTickSeconds { get; init; } = SleepWakeSettingNames.DefaultScheduleTickSeconds;

    /// <summary>How often a waking service is asked whether it is ready.</summary>
    public TimeSpan WakePollInterval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Operator policy per service (<c>sleepwake.policy.&lt;service&gt;</c>). Ignored when the module did not allow it.</summary>
    public IReadOnlyDictionary<string, SleepPolicy> Policies { get; init; } = new Dictionary<string, SleepPolicy>(StringComparer.Ordinal);

    /// <summary>Idle timeout in minutes per service (<c>sleepwake.idle_timeout_minutes.&lt;service&gt;</c>). Floor: 1.</summary>
    public IReadOnlyDictionary<string, int> IdleTimeoutMinutes { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>The drain timeout as a span.</summary>
    public TimeSpan DrainTimeout => TimeSpan.FromSeconds(DrainTimeoutSeconds);

    /// <summary>The wake timeout as a span.</summary>
    public TimeSpan WakeTimeout => TimeSpan.FromSeconds(WakeTimeoutSeconds);

    /// <summary>The first problem with these options, or null.</summary>
    public string? Validate()
    {
        if (DrainTimeoutSeconds < 1 || WakeTimeoutSeconds < 1)
        {
            return "drain and wake timeouts must be at least 1 second.";
        }

        if (WakeRetryMax < 0)
        {
            return "wake retry max may not be negative.";
        }

        if (MaxWakesPerHour < 1)
        {
            return "max wakes per hour must be at least 1.";
        }

        if (ScheduleTickSeconds < 1)
        {
            return "schedule tick must be at least 1 second.";
        }

        return IdleTimeoutMinutes.Any(kv => kv.Value < 1) ? "idle timeout is at least 1 minute." : null;
    }

    /// <summary>Reads <c>Bazaar:SleepWake</c>. Throws <see cref="InvalidOperationException"/> for a bad value.</summary>
    public static SleepWakeOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SleepWakeSettingNames.SectionName);
        var options = new SleepWakeOptions
        {
            Enabled = section["Enabled"] is { Length: > 0 } enabled
                ? bool.TryParse(enabled, out var on) ? on : throw Bad("Enabled", "true or false")
                : false,
            DrainTimeoutSeconds = Int(section, "DrainTimeoutSeconds", SleepWakeSettingNames.DefaultDrainTimeoutSeconds),
            WakeTimeoutSeconds = Int(section, "WakeTimeoutSeconds", SleepWakeSettingNames.DefaultWakeTimeoutSeconds),
            WakeRetryMax = Int(section, "WakeRetryMax", SleepWakeSettingNames.DefaultWakeRetryMax),
            MaxWakesPerHour = Int(section, "MaxWakesPerHour", SleepWakeSettingNames.DefaultMaxWakesPerHour),
            ScheduleTickSeconds = Int(section, "ScheduleTickSeconds", SleepWakeSettingNames.DefaultScheduleTickSeconds),
            Policies = section.GetSection("Policy").GetChildren()
                .ToDictionary(c => c.Key, c => ParsePolicy(c.Key, c.Value), StringComparer.Ordinal),
            IdleTimeoutMinutes = section.GetSection("IdleTimeoutMinutes").GetChildren()
                .ToDictionary(c => c.Key, c => Int(section.GetSection("IdleTimeoutMinutes"), c.Key, 30), StringComparer.Ordinal),
        };
        return options.Validate() is { } problem
            ? throw new InvalidOperationException($"{SleepWakeSettingNames.SectionName}: {problem}")
            : options;
    }

    private static SleepPolicy ParsePolicy(string service, string? text) => text?.ToUpperInvariant() switch
    {
        "NEVER" => SleepPolicy.Never,
        "IDLE" or "IDLETIMEOUT" or "IDLE_TIMEOUT" => SleepPolicy.IdleTimeout,
        "SCHEDULED" or "SCHEDULEDONLY" or "SCHEDULED_ONLY" => SleepPolicy.ScheduledOnly,
        _ => throw Bad($"Policy:{service}", "never, idle_timeout or scheduled_only"),
    };

    private static int Int(IConfigurationSection section, string key, int fallback)
    {
        if (section[key] is not { Length: > 0 } text)
        {
            return fallback;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : throw Bad(key, "a whole number");
    }

    private static InvalidOperationException Bad(string key, string expected) =>
        new($"{SleepWakeSettingNames.SectionName}:{key} must be {expected}.");
}

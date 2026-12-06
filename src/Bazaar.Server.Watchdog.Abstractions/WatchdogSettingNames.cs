namespace Bazaar.Server.Watchdog;

/// <summary>Names and shipped defaults of the <c>watchdog.*</c> settings (doc 75 section 5.11). Pure constants.</summary>
public static class WatchdogSettingNames
{
    /// <summary>Seconds between a service's kicks.</summary>
    public const string KickIntervalSeconds = "watchdog.kick_interval_seconds";

    /// <summary>Seconds of silence before an instance is silent. At least twice the kick interval.</summary>
    public const string TimeoutSeconds = "watchdog.timeout_seconds";

    /// <summary>Seconds between detector passes.</summary>
    public const string CheckIntervalSeconds = "watchdog.check_interval_seconds";

    /// <summary>Seconds a new or resumed instance has to make its first kick.</summary>
    public const string StartupGraceSeconds = "watchdog.startup_grace_seconds";

    /// <summary>Resibo deep-dive 34 section 8 default.</summary>
    public const int DefaultKickIntervalSeconds = 15;

    /// <summary>Resibo deep-dive 34 section 8 default.</summary>
    public const int DefaultTimeoutSeconds = 60;

    /// <summary>Doc 75 section 5.2 default.</summary>
    public const int DefaultCheckIntervalSeconds = 5;

    /// <summary>Doc 75 section 5.11 default.</summary>
    public const int DefaultStartupGraceSeconds = 120;

    /// <summary>The timeout is never below this many kick intervals (doc 75 section 5.2, a floor).</summary>
    public const int TimeoutFloorFactor = 2;

    /// <summary>The configuration section the module binds.</summary>
    public const string SectionName = "Bazaar:Watchdog";

    /// <summary>The id of the module and of its principal.</summary>
    public const string ModuleId = "watchdog";
}

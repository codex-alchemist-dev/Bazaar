using Cdax.Settings;

namespace Bazaar.Server.SleepWake;

/// <summary>
/// The operator's <c>sleepwake.*</c> keys (doc 75 section 5.11) that the coordinator reads. All install scope, operator-changed.
/// <c>sleepwake.enabled</c> is off so an install behaves exactly as before until the operator opts in. Loosening
/// <c>sleepwake.max_wakes_per_hour</c> (raising it above the shipped 12) needs the owner (doc 75: "yes if loosened"), so a flapping
/// client cannot be allowed to start and stop a heavy process in a loop by an unreviewed change.
/// </summary>
public static class SleepWakeSettings
{
    public static readonly SettingKey<bool> Enabled = new(
        SleepWakeSettingNames.Enabled, false, SettingScope.Install, SettingRole.Operator,
        "Turns idle sleeping and scheduled wakes on. Off until the operator opts in.");

    public static readonly SettingKey<int> DrainTimeoutSeconds = new(
        SleepWakeSettingNames.DrainTimeoutSeconds, SleepWakeSettingNames.DefaultDrainTimeoutSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds a draining service has to finish in-flight work before it is stopped.",
        validate: value => value is < 1 or > 3600 ? "must be 1 to 3600." : null);

    public static readonly SettingKey<int> WakeTimeoutSeconds = new(
        SleepWakeSettingNames.WakeTimeoutSeconds, SleepWakeSettingNames.DefaultWakeTimeoutSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds a waking service has to become ready before the wake fails.",
        validate: value => value is < 1 or > 3600 ? "must be 1 to 3600." : null);

    public static readonly SettingKey<int> WakeRetryMax = new(
        SleepWakeSettingNames.WakeRetryMax, SleepWakeSettingNames.DefaultWakeRetryMax, SettingScope.Install, SettingRole.Operator,
        "Automatic wake retries after a failure. After that a force wake is needed.",
        validate: value => value is < 0 or > 10 ? "must be 0 to 10." : null);

    public static readonly SettingKey<int> MaxWakesPerHour = new(
        SleepWakeSettingNames.MaxWakesPerHour, SleepWakeSettingNames.DefaultMaxWakesPerHour, SettingScope.Install, SettingRole.Operator,
        "Wakes in an hour before a service is pinned awake. Raising it above the default needs the owner.",
        ApprovalTier.Tier2,
        validate: value => value is < 1 or > 1000 ? "must be 1 to 1000." : null,
        requiresApprovalFor: value => value > SleepWakeSettingNames.DefaultMaxWakesPerHour);

    public static readonly SettingKey<int> ScheduleTickSeconds = new(
        SleepWakeSettingNames.ScheduleTickSeconds, SleepWakeSettingNames.DefaultScheduleTickSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds between idle and schedule checks.",
        validate: value => value is < 1 or > 3600 ? "must be 1 to 3600." : null);

    public static IReadOnlyList<SettingDefinition> All { get; } =
        [Enabled, DrainTimeoutSeconds, WakeTimeoutSeconds, WakeRetryMax, MaxWakesPerHour, ScheduleTickSeconds];
}

/// <summary>The SleepWake module's contribution to the settings registry (doc 03).</summary>
public sealed class SleepWakeSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => SleepWakeSettings.All;
}

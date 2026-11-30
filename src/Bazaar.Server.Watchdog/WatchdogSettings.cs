using Cdax.Settings;

namespace Bazaar.Server.Watchdog;

/// <summary>
/// The operator's <c>watchdog.*</c> keys (doc 75 section 5.11). All install scope, operator-changed, no approval. Each validator
/// holds the per-key bounds; the cross-key floor (timeout at least twice the kick interval) is checked where the values meet, in
/// <see cref="WatchdogOptions.Validate"/> and <see cref="WatchdogOptions.Resolve"/>.
/// </summary>
public static class WatchdogSettings
{
    public static readonly SettingKey<int> KickIntervalSeconds = new(
        WatchdogSettingNames.KickIntervalSeconds, WatchdogSettingNames.DefaultKickIntervalSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds between a watched service's kicks.",
        validate: value => value is < 1 or > 3600 ? "must be 1 to 3600." : null);

    public static readonly SettingKey<int> TimeoutSeconds = new(
        WatchdogSettingNames.TimeoutSeconds, WatchdogSettingNames.DefaultTimeoutSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds of silence before an instance is reported silent. At least twice the kick interval.",
        validate: value => value is < 2 or > 86400 ? "must be 2 to 86400, and at least twice the kick interval." : null);

    public static readonly SettingKey<int> CheckIntervalSeconds = new(
        WatchdogSettingNames.CheckIntervalSeconds, WatchdogSettingNames.DefaultCheckIntervalSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds between detector passes.",
        validate: value => value is < 1 or > 300 ? "must be 1 to 300." : null);

    public static readonly SettingKey<int> StartupGraceSeconds = new(
        WatchdogSettingNames.StartupGraceSeconds, WatchdogSettingNames.DefaultStartupGraceSeconds, SettingScope.Install, SettingRole.Operator,
        "Seconds a new or resumed instance has to make its first kick before it counts as silent or unseen-expired.",
        validate: value => value is < 0 or > 3600 ? "must be 0 to 3600." : null);

    public static IReadOnlyList<SettingDefinition> All { get; } = [KickIntervalSeconds, TimeoutSeconds, CheckIntervalSeconds, StartupGraceSeconds];
}

/// <summary>The Watchdog module's contribution to the settings registry (doc 03).</summary>
public sealed class WatchdogSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => WatchdogSettings.All;
}

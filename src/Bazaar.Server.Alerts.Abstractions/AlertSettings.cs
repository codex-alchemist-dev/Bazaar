using Cdax.Settings;

namespace Bazaar.Server.Alerts;

/// <summary>
/// The Alert module's operator settings (docs/design/96 section 11). The per-tier policy keys (<c>alerts.policy.&lt;tier&gt;.*</c>) are
/// declared in <see cref="AlertPolicySettings"/> for each tier name of its catalogue (the shipped three and the names the setup wizard
/// offers); any other tier key in <c>alerts.tiers</c> takes the shipped default for its rank.
/// </summary>
public static class AlertSettings
{
    /// <summary>The fewest tiers (matches <c>AlertTierRegistry.MinTiers</c>).</summary>
    public const int MinTiers = 2;

    /// <summary>The most tiers (matches <c>AlertTierRegistry.MaxTiers</c>).</summary>
    public const int MaxTiers = 6;

    private static Func<int, string?> AtLeast(int min) => v => v >= min ? null : $"Must be at least {min}.";

    public static readonly SettingKey<IReadOnlyList<string>> Tiers = new(
        "alerts.tiers", ["green", "yellow", "red"], SettingScope.Install, SettingRole.Operator,
        "Alert tiers from lowest to highest, two to six keys. The top tier is never quieted and never cleared by silence.",
        validate: v => v.Count is >= MinTiers and <= MaxTiers
            && v.Distinct(StringComparer.Ordinal).Count() == v.Count
            && v.All(k => k.Length is > 0 and <= 32 && char.IsAsciiLetterLower(k[0]) && k.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
            ? null
            : "Give two to six distinct tier keys of lower-case letters, digits and underscores, each starting with a letter.");

    public static readonly SettingKey<string> DefaultGc = new(
        "alerts.default_gc", "general", SettingScope.Install, SettingRole.Operator,
        "GC type that receives an alert line when the alert's subject has no GC of its own.");

    public static readonly SettingKey<int> MinLinesBetween = new(
        "alerts.gc.min_lines_between", 20, SettingScope.Install, SettingRole.Operator,
        "Messages that must pass in a GC before a reminder line is posted there again.", validate: AtLeast(0));

    public static readonly SettingKey<string> QuietWindow = new(
        "alerts.quiet_window", "off", SettingScope.Install, SettingRole.Operator,
        "Daily UTC window (HH:mm-HH:mm) that holds back every tier except the top one, or off.",
        validate: v => AlertQuietWindow.TryParse(v, out _) ? null : "Give off, or a window such as 22:00-06:00 (UTC).");

    public static readonly SettingKey<int> YellowEscalateToRedHours = new(
        "alerts.tier.yellow.escalate_to_red_hours", 0, SettingScope.Install, SettingRole.Operator,
        "Hours an unacknowledged yellow alert waits before it is raised to red. 0 is off.", validate: AtLeast(0));

    public static readonly SettingKey<int> SnoozeMaxHours = new(
        "alerts.snooze_max_hours", 24, SettingScope.Install, SettingRole.Operator,
        "Longest snooze, in hours.", validate: AtLeast(1));

    public static readonly SettingKey<int> RemindersPerHourPerRecipient = new(
        "alerts.reminders_per_hour_per_recipient", 12, SettingScope.Install, SettingRole.Operator,
        "Reminder lines one recipient gets per hour before they fold into a summary.", validate: AtLeast(1));

    public static readonly SettingKey<bool> RedEmergencyInterrupt = new(
        "alerts.red.emergency_interrupt", false, SettingScope.Install, SettingRole.Owner,
        "Whether a red alert asks the Interrupt System for an emergency push (system source only).", ApprovalTier.Tier2);

    public static readonly SettingKey<int> PublishPerMinute = new(
        "alerts.publish.per_minute", 60, SettingScope.Install, SettingRole.Operator,
        "Alerts one producer may publish per minute before the overflow is counted and shown.", validate: AtLeast(1));

    public static readonly SettingKey<int> RetentionDays = new(
        "alerts.retention_days", 365, SettingScope.Install, SettingRole.Operator,
        "Days a resolved alert is kept.", validate: AtLeast(1));

    public static readonly SettingKey<IReadOnlyList<string>> NotifyRecipients = new(
        "alerts.notify.recipients", [], SettingScope.Install, SettingRole.Operator,
        "Who the notification channels send reminders to, as 'channel_id=recipient' entries (an address, a device token). A channel with no entry is skipped.",
        validate: AlertPolicySettings.CheckRecipients);

    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        Tiers, DefaultGc, MinLinesBetween, QuietWindow, YellowEscalateToRedHours, SnoozeMaxHours,
        RemindersPerHourPerRecipient, RedEmergencyInterrupt, PublishPerMinute, RetentionDays, NotifyRecipients,
        .. AlertPolicySettings.AllTierKeys,
    ];
}

/// <summary>The Alert module's contribution to the settings registry.</summary>
public sealed class AlertSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => AlertSettings.All;
}

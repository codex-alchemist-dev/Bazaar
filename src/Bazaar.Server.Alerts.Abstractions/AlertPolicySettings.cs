using System.Text.RegularExpressions;
using Cdax.Settings;

namespace Bazaar.Server.Alerts;

/// <summary>The four per-tier policy keys of one tier (docs/design/96 section 11).</summary>
/// <param name="TierKey">The tier key the keys belong to.</param>
/// <param name="ReminderIntervalMin"><c>alerts.policy.&lt;tier&gt;.reminder_interval_min</c>: minutes between reminders while Open. 0 is off.</param>
/// <param name="ReminderMax"><c>alerts.policy.&lt;tier&gt;.reminder_max</c>: reminders at that interval before the slow interval (or none) applies.</param>
/// <param name="Channels"><c>alerts.policy.&lt;tier&gt;.channels</c>: delivery channel ids.</param>
/// <param name="EscalationMin"><c>alerts.policy.&lt;tier&gt;.escalation_min</c>: minutes before the owner chain steps up. 0 is off.</param>
public sealed record AlertTierPolicyKeys(
    string TierKey,
    SettingKey<int> ReminderIntervalMin,
    SettingKey<int> ReminderMax,
    SettingKey<IReadOnlyList<string>> Channels,
    SettingKey<int> EscalationMin);

/// <summary>
/// Per-tier policy settings (docs/design/96 sections 6 and 11). Tiers are registry rows, so the keys are per tier key. A key is a
/// static definition, so the install registers them for <see cref="TierCatalogue"/>: green, yellow and red as shipped, and the
/// names the setup wizard offers when the operator wants more tiers. Floor, not a setting: the top tier's reminder interval cannot
/// be turned off (the validator holds it for the names that can be top, and <c>AlertPolicySource</c> holds it for any other).
/// </summary>
public static partial class AlertPolicySettings
{
    /// <summary>Reserved channel token: the Alerts pane and start-screen tile. Not a registry channel.</summary>
    public const string InClientChannel = "in_client";

    /// <summary>Reserved channel token: the GC line (docs/design/96 section 7). Not a registry channel.</summary>
    public const string GcChannel = "gc";

    /// <summary>Longest reminder interval: 24 hours, in minutes.</summary>
    public const int MaxIntervalMin = 1440;

    /// <summary>Most reminders at the fast interval.</summary>
    public const int MaxReminders = 1000;

    /// <summary>Most channels a tier may name.</summary>
    public const int MaxChannels = 16;

    private static readonly Regex _channelToken = ChannelTokenRegex();

    /// <summary>The tier names that have registered policy keys, lowest to highest in the wizard's order.</summary>
    public static IReadOnlyList<string> TierCatalogue { get; } = ["blue", "green", "yellow", "orange", "red", "black"];

    /// <summary>The per-tier keys, by tier name in <see cref="TierCatalogue"/>.</summary>
    public static IReadOnlyDictionary<string, AlertTierPolicyKeys> ByTier { get; } =
        TierCatalogue.Select(Create).ToDictionary(k => k.TierKey, StringComparer.Ordinal);

    /// <summary>Every per-tier key, for the settings contribution.</summary>
    public static IReadOnlyList<SettingDefinition> AllTierKeys { get; } =
        [.. ByTier.Values.SelectMany(k => new SettingDefinition[] { k.ReminderIntervalMin, k.ReminderMax, k.Channels, k.EscalationMin })];

    /// <summary>The keys of a tier, or null when the tier name has none registered.</summary>
    public static AlertTierPolicyKeys? For(string tierKey) => ByTier.GetValueOrDefault(tierKey);

    /// <summary>Checks the <c>alerts.notify.recipients</c> entries: each is <c>channel_id=recipient</c> with a non-empty recipient.</summary>
    internal static string? CheckRecipients(IReadOnlyList<string> entries)
    {
        if (entries.Count > 64)
        {
            return "Give at most 64 recipients.";
        }

        foreach (var entry in entries)
        {
            var at = entry.IndexOf('=', StringComparison.Ordinal);
            if (at <= 0 || at == entry.Length - 1 || !_channelToken.IsMatch(entry[..at]) || entry.Any(char.IsControl))
            {
                return "Each recipient is 'channel_id=recipient', for example 'mail=owner@example.com'.";
            }
        }

        return null;
    }

    private static AlertTierPolicyKeys Create(string tier)
    {
        var (interval, max, channels, escalation, mayBeTop) = tier switch
        {
            "blue" or "green" => (0, 0, new[] { InClientChannel }, 0, false),
            "yellow" or "orange" => (240, 6, new[] { InClientChannel, GcChannel }, 0, false),
            _ => (15, 8, new[] { InClientChannel, GcChannel, "push", "email" }, 15, true),
        };

        var prefix = $"alerts.policy.{tier}.";
        return new AlertTierPolicyKeys(
            tier,
            new SettingKey<int>(prefix + "reminder_interval_min", interval, SettingScope.Install, SettingRole.Operator,
                $"Minutes between reminders for an open {tier} alert, 1 to 1440; 0 is off" + (mayBeTop ? ", except that this tier may be the top tier, which is never silent." : "."),
                validate: v => CheckInterval(v, mayBeTop)),
            new SettingKey<int>(prefix + "reminder_max", max, SettingScope.Install, SettingRole.Operator,
                $"Reminders for an open {tier} alert at the fast interval before the slow one applies.",
                validate: v => v is >= 0 and <= MaxReminders ? null : $"Must be 0 to {MaxReminders}."),
            new SettingKey<IReadOnlyList<string>>(prefix + "channels", channels, SettingScope.Install, SettingRole.Operator,
                $"Channels that carry {tier} alerts: in_client, gc, and doc 94 channel ids such as push or email.",
                validate: CheckChannels),
            new SettingKey<int>(prefix + "escalation_min", escalation, SettingScope.Install, SettingRole.Operator,
                $"Minutes an unacknowledged {tier} alert waits before the owner chain steps up; 0 is off.",
                validate: v => v is >= 0 and <= MaxIntervalMin ? null : $"Must be 0 to {MaxIntervalMin}."));
    }

    private static string? CheckInterval(int minutes, bool mayBeTop) =>
        minutes is < 0 or > MaxIntervalMin ? $"Must be 0 (off) or 1 to {MaxIntervalMin}."
        : minutes == 0 && mayBeTop ? "The top tier is never silent: the interval must be at least 1 minute."
        : null;

    private static string? CheckChannels(IReadOnlyList<string> channels) =>
        channels.Count > MaxChannels || channels.Any(c => !_channelToken.IsMatch(c)) || channels.Distinct(StringComparer.Ordinal).Count() != channels.Count
            ? $"Give at most {MaxChannels} distinct channel ids of lower-case letters, digits, dots, hyphens and underscores."
            : null;

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ChannelTokenRegex();
}

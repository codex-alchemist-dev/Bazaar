using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cdax.Settings;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>One entry of <c>mail.delivery.mailbox_agents</c>: mail for <see cref="Address"/> goes to the agent and the inbox GC named here.</summary>
/// <param name="Address">The mailbox address, already lowercase.</param>
/// <param name="AgentId">The agent's id, as a GUID in the <c>D</c> form.</param>
/// <param name="InboxGcId">The inbox GC's id, as a GUID in the <c>D</c> form. The GC must already exist.</param>
public sealed record MailboxAgentEntry(
    [property: JsonPropertyName("address")] string Address,
    [property: JsonPropertyName("agent_id")] string AgentId,
    [property: JsonPropertyName("inbox_gc_id")] string InboxGcId);

/// <summary>
/// The delivery module's operator settings (doc 22, "Mailbox-to-agent map and the held-mail sweeper", PROPOSED). The map defaults to empty,
/// which keeps the store-only behaviour. The sweeper numbers are bounded by their validators, so a setting can neither switch retries off
/// by accident nor make them tight enough to hammer the reader. Every change is audited by the settings store.
/// </summary>
public static partial class DeliverySettings
{
    /// <summary>The most entries the map may hold.</summary>
    public const int MaxMapEntries = 1000;

    /// <summary>The longest wait between two attempts on one message, whatever the base and the attempt count.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(24);

    /// <summary>The setting name of <see cref="MailboxAgents"/>.</summary>
    public const string MailboxAgentsName = "mail.delivery.mailbox_agents";

    private const int _maxAddressChars = 254;

    public static readonly SettingKey<IReadOnlyList<MailboxAgentEntry>> MailboxAgents = new(
        MailboxAgentsName, [], SettingScope.Install, SettingRole.Operator,
        "Which agent and inbox GC each mailbox address delivers to: a list of address, agent id and inbox GC id. Empty (default) means mail is stored only.",
        validate: CheckMap);

    public static readonly SettingKey<int> SweeperMinAgeMinutes = new(
        "mail.delivery.sweeper.min_age_minutes", 10, SettingScope.Install, SettingRole.Operator,
        "How old a held message must be before the sweeper retries it, in minutes (1 to 10080). Default 10.",
        validate: value => Between(value, 1, 10080));

    public static readonly SettingKey<int> SweeperMaxAttempts = new(
        "mail.delivery.sweeper.max_attempts", 5, SettingScope.Install, SettingRole.Operator,
        "Sweeper attempts per held message before it is left held for good and reported in health (1 to 50). Default 5.",
        validate: value => Between(value, 1, 50));

    public static readonly SettingKey<int> SweeperBatchSize = new(
        "mail.delivery.sweeper.batch_size", 20, SettingScope.Install, SettingRole.Operator,
        "Most held messages one sweeper pass retries (1 to 200). Default 20.",
        validate: value => Between(value, 1, 200));

    public static readonly SettingKey<int> SweeperIntervalSeconds = new(
        "mail.delivery.sweeper.interval_seconds", 60, SettingScope.Install, SettingRole.Operator,
        "Seconds between sweeper passes (5 to 3600). Default 60.",
        validate: value => Between(value, 5, 3600));

    public static readonly SettingKey<int> SweeperBackoffBaseMinutes = new(
        "mail.delivery.sweeper.backoff_base_minutes", 5, SettingScope.Install, SettingRole.Operator,
        "Wait after a message's first sweeper attempt, in minutes; it doubles with each attempt, at most 24 hours (1 to 1440). Default 5.",
        validate: value => Between(value, 1, 1440));

    /// <summary>Every key this module registers.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
        [MailboxAgents, SweeperMinAgeMinutes, SweeperMaxAttempts, SweeperBatchSize, SweeperIntervalSeconds, SweeperBackoffBaseMinutes];

    /// <summary>The route target of an entry that passed validation.</summary>
    internal static MailInboxRoute ToRoute(MailboxAgentEntry entry) =>
        new(Guid.ParseExact(entry.AgentId, "D"), Guid.ParseExact(entry.InboxGcId, "D"));

    private static string? Between(int value, int low, int high) =>
        value >= low && value <= high ? null : string.Create(CultureInfo.InvariantCulture, $"must be {low} to {high}.");

    private static string? CheckMap(IReadOnlyList<MailboxAgentEntry> entries)
    {
        if (entries.Count > MaxMapEntries)
        {
            return $"'{MailboxAgentsName}' holds at most {MaxMapEntries} entries.";
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || entry.Address is null || entry.AgentId is null || entry.InboxGcId is null)
            {
                return $"'{MailboxAgentsName}' entries need an address, an agent id and an inbox GC id.";
            }

            if (entry.Address.Length > _maxAddressChars || !AddressPattern().IsMatch(entry.Address))
            {
                return $"'{MailboxAgentsName}' address '{Shorten(entry.Address)}' must be a lowercase local@domain address.";
            }

            if (!IsGuid(entry.AgentId))
            {
                return $"'{MailboxAgentsName}' agent id for '{entry.Address}' must be a non-empty GUID.";
            }

            if (!IsGuid(entry.InboxGcId))
            {
                return $"'{MailboxAgentsName}' inbox GC id for '{entry.Address}' must be a non-empty GUID.";
            }

            if (!seen.Add(entry.Address))
            {
                return $"'{MailboxAgentsName}' lists '{entry.Address}' twice.";
            }
        }

        return null;
    }

    private static bool IsGuid(string text) =>
        Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty && string.Equals(text, id.ToString("D"), StringComparison.Ordinal);

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..60] + "...";

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._+-]{0,63}@[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$", RegexOptions.CultureInvariant, 200)]
    private static partial Regex AddressPattern();
}

/// <summary>The delivery module's contribution to the settings registry. <see cref="MailDeliveryComponent"/> registers it.</summary>
public sealed class DeliverySettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => DeliverySettings.All;
}

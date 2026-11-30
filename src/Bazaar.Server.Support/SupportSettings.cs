using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Support;

/// <summary>
/// The <c>support.*</c> registry rows (doc 77 section 15). All install scope, operator-changed. Widening what an agent may file,
/// removing the owner-only reassign rule, and turning attachments on need owner approval (Tier 2). The doc's
/// <c>support.gc_bridge.gc_id</c> row belongs to the optional GC bridge module, not here.
/// </summary>
public static class SupportSettings
{
    private static readonly string[] _defaultAgentCategories = [nameof(TicketCategory.AccessRequest), nameof(TicketCategory.PlatformProblem)];

    public static readonly SettingKey<int> AutoCloseDays = new(
        "support.auto_close_days", 14, SettingScope.Install, SettingRole.Operator,
        "Days a resolved ticket may sit with no activity before it closes by itself. Only resolved tickets auto-close.", validate: Range(1, 90));

    public static readonly SettingKey<int> UserMaxOpen = new(
        "support.user.max_open", 20, SettingScope.Install, SettingRole.Operator,
        "Most open tickets one person may have at once.", validate: Range(1, 1000));

    public static readonly SettingKey<bool> AgentFileEnabled = new(
        "support.agent.file.enabled", true, SettingScope.Install, SettingRole.Operator,
        "Let agents file tickets for the human queue, in the allowed categories only. Agents never resolve tickets.");

    public static readonly SettingKey<int> AgentMaxOpen = new(
        "support.agent.max_open", 3, SettingScope.Install, SettingRole.Operator,
        "Most open tickets one agent may have at once.", validate: Range(1, 100));

    public static readonly SettingKey<int> AgentCooldownMinutes = new(
        "support.agent.cooldown_minutes", 5, SettingScope.Install, SettingRole.Operator,
        "Minutes an agent must wait between filing two tickets. 0 turns the cooldown off.", validate: Range(0, 1440));

    public static readonly SettingKey<IReadOnlyList<string>> AgentCategories = new(
        "support.agent.categories", _defaultAgentCategories, SettingScope.Install, SettingRole.Operator,
        "Ticket categories an agent may file. Adding a category lets agents reach the human queue with more kinds of request, so it needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v.Any(c => !_defaultAgentCategories.Contains(c, StringComparer.Ordinal)),
        validate: v => v.Count > Enum.GetValues<TicketCategory>().Length || v.Any(c => !Enum.TryParse<TicketCategory>(c, out var parsed) || !Enum.IsDefined(parsed) || c != parsed.ToString())
            ? "must be distinct, valid ticket category names." : null);

    public static readonly SettingKey<bool> ReassignRequiresOwner = new(
        "support.reassign.requires_owner", true, SettingScope.Install, SettingRole.Operator,
        "Taking or giving away a colleague's ticket needs the support.reassign capability (the owner by default). Turning this off lets any staff member do it.",
        ApprovalTier.Tier2, requiresApprovalFor: v => !v);

    public static readonly SettingKey<bool> AttachmentsEnabled = new(
        "support.attachments.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Allow screenshots on tickets through the Blobs module. A screenshot may carry personal data, so turning this on needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static readonly SettingKey<int> MessageMaxChars = new(
        "support.message.max_chars", 8000, SettingScope.Install, SettingRole.Operator,
        "Longest ticket message, in characters.", validate: Range(100, 100_000));

    public static readonly SettingKey<int> RetentionDays = new(
        "support.retention_days", 0, SettingScope.Install, SettingRole.Operator,
        "Reserved. 0 keeps tickets for ever, matching the append-only stance. Retention and erasure are OPEN (doc 77 question 10) and nothing is deleted yet.",
        validate: Range(0, 36500));

    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        AutoCloseDays, UserMaxOpen, AgentFileEnabled, AgentMaxOpen, AgentCooldownMinutes, AgentCategories, ReassignRequiresOwner,
        AttachmentsEnabled, MessageMaxChars, RetentionDays,
    ];

    private static Func<int, string?> Range(int min, int max) =>
        v => v < min || v > max ? $"must be {min} to {max}." : null;
}

/// <summary>The support module's contribution to the settings registry (doc 03).</summary>
public sealed class SupportSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => SupportSettings.All;
}

/// <summary>The default capability checker: every human member may file (<c>support.file</c>); nothing else is granted until the host binds the roles module.</summary>
public sealed class FileOnlyCapabilityChecker : ISupportCapabilityChecker
{
    public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return ValueTask.FromResult(actor.Kind == PrincipalKind.User && capability == SupportCapabilities.File);
    }
}

/// <summary>The shipped defaults of every support setting. The host binds a provider that reads the settings registry.</summary>
public sealed class DefaultSupportOptionsProvider : ISupportOptionsProvider
{
    public SupportOptions Current { get; } = new();
}

using Cdax.Settings;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// The VM egress operator settings (doc 16 WP9, DECISIONS-LOG round 13). Install scope, operator-changed; the registry audits every change.
/// Tighten-only: the value may be raised above the shipped floor, never lowered below it.
/// </summary>
public static class VmEgressSettings
{
    /// <summary>The setting name.</summary>
    public const string AllowlistChangeApprovalName = "vm.egress.allowlist_change_approval";

    /// <summary>
    /// The approval tier for growing an agent's allowlist (doc 15 tier, floor Tier 2). Shipped default is the floor. A value below the floor
    /// is refused by the registry, so an operator can only require a stricter approval.
    /// </summary>
    public static readonly SettingKey<int> AllowlistChangeApproval = new(
        "vm.egress.allowlist_change_approval", VmEgressOptions.ApprovalTierFloor, SettingScope.Install, SettingRole.Operator,
        "Approval tier for growing an agent's egress allowlist. Floor 2; the value may only be raised, and a shrink applies at once.",
        validate: CheckTier);

    /// <summary>Shortest decider timer the setting accepts, in seconds.</summary>
    public const int DeciderTimeoutMinSeconds = 1;

    /// <summary>Longest decider timer the setting accepts, in seconds. A parked connection holds a slot, so the timer stays short.</summary>
    public const int DeciderTimeoutMaxSeconds = 30;

    /// <summary>
    /// <c>vm.egress.decider_timeout</c> (PROPOSED, doc 16 WP9): seconds the egress decider has to answer. Expiry is always a deny; only the length
    /// is operator-chosen. Shipped default 5.
    /// </summary>
    public static readonly SettingKey<int> DeciderTimeoutSeconds = new(
        "vm.egress.decider_timeout", 5, SettingScope.Install, SettingRole.Operator,
        "Seconds the egress decider has to answer one request (1 to 30). Running out of time is always a refusal.",
        validate: CheckTimeout);

    /// <summary>Every VM egress setting key.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [AllowlistChangeApproval, DeciderTimeoutSeconds];

    private static string? CheckTimeout(int value) =>
        value is >= DeciderTimeoutMinSeconds and <= DeciderTimeoutMaxSeconds
            ? null
            : $"'vm.egress.decider_timeout' must be between {DeciderTimeoutMinSeconds} and {DeciderTimeoutMaxSeconds} seconds; got {value}.";

    private static string? CheckTier(int value) =>
        value >= VmEgressOptions.ApprovalTierFloor
            ? null
            : $"'{AllowlistChangeApprovalName}' must be at least {VmEgressOptions.ApprovalTierFloor}; got {value}.";
}

/// <summary>The egress module's contribution to the settings registry. The host registers it.</summary>
public sealed class VmEgressSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => VmEgressSettings.All;
}

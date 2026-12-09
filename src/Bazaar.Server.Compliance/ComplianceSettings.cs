using Cdax.Settings;

namespace Bazaar.Server.Compliance;

/// <summary>
/// <c>compliance.dsr.due_days</c> and <c>compliance.reports.overlay_dir</c> (docs/design/32 Settings table; doc 48 section 12). Install scope,
/// owner-changed. The names are literals here, as the settings doc coverage check reads them from source; <see cref="ComplianceSettingNames"/> holds the same text. Lengthening the due date beyond the shipped 30 days loosens a compliance floor, so it needs owner approval and counsel review.
/// </summary>
public static class ComplianceSettings
{
    /// <summary>Days from receipt to the due date of a data-subject request.</summary>
    public static readonly SettingKey<int> DsrDueDays = new(
        "compliance.dsr.due_days", ComplianceSettingNames.DefaultDsrDueDays, SettingScope.Install, SettingRole.Owner,
        "Days from receipt to the due date of a data-subject request (export, deletion or access). Lengthening it needs the owner's approval and counsel review.",
        ApprovalTier.Tier2,
        validate: CheckDueDays,
        requiresApprovalFor: v => v > ComplianceSettingNames.DefaultDsrDueDays);

    /// <summary>A directory of jurisdiction overlay files for the report templates. Empty means none.</summary>
    public static readonly SettingKey<string> ReportOverlayDirectory = new(
        "compliance.reports.overlay_dir", string.Empty, SettingScope.Install, SettingRole.Owner,
        "Directory of jurisdiction overlay files (JSON) merged into the compliance report templates. Empty means no overlays.",
        validate: CheckDirectory);

    /// <summary>Every compliance setting.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [DsrDueDays, ReportOverlayDirectory];

    internal static string? CheckDueDays(int value) =>
        value is >= 1 and <= ComplianceSettingNames.MaxDsrDueDays ? null : $"must be between 1 and {ComplianceSettingNames.MaxDsrDueDays}.";

    internal static string? CheckDirectory(string value) =>
        value.Length <= 1024 && !value.Contains('\0', StringComparison.Ordinal) ? null : "must be a path of at most 1024 characters.";
}

/// <summary>The compliance module's contribution to the settings registry (doc 03).</summary>
public sealed class ComplianceSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ComplianceSettings.All;
}

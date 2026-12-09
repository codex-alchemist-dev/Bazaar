namespace Bazaar.Server.Compliance;

/// <summary>
/// Names of the compliance settings (docs/design/48-gap-decisions-security-identity.md section 12, docs/design/32 Settings table).
/// Pure constants.
/// </summary>
public static class ComplianceSettingNames
{
    /// <summary>Setting <c>compliance.dsr.due_days</c>: days from receipt to the due date of a data-subject request.</summary>
    public const string DsrDueDays = "compliance.dsr.due_days";

    /// <summary>Setting <c>compliance.reports.overlay_dir</c>: an operator directory of jurisdiction overlay files. Empty means none.</summary>
    public const string ReportOverlayDirectory = "compliance.reports.overlay_dir";

    /// <summary>The shipped default of <see cref="DsrDueDays"/>.</summary>
    public const int DefaultDsrDueDays = 30;

    /// <summary>The largest accepted value of <see cref="DsrDueDays"/>.</summary>
    public const int MaxDsrDueDays = 365;
}

namespace Bazaar.Server.Enforcement;

/// <summary>What the operator does when a restriction is not <see cref="EnforcementLevel.Full"/>.</summary>
public enum EnforcementMode
{
    /// <summary>Start anyway and report the gap. The shipped default.</summary>
    Warn,

    /// <summary>Refuse to start.</summary>
    Refuse,
}

/// <summary>Which optional parts of an instance are in use, so the egress and mount rules apply only when they are.</summary>
/// <param name="NetworkEnabled">The instance asks for network access.</param>
/// <param name="HasMounts">The instance has mounts.</param>
public sealed record InstanceUse(bool NetworkEnabled, bool HasMounts);

/// <summary>The outcome of the start rule.</summary>
/// <param name="Allowed">True when the instance may start.</param>
/// <param name="Refusals">The restrictions that block the start.</param>
/// <param name="Warnings">Restrictions below Full that do not block the start.</param>
public sealed record EnforcementStartDecision(
    bool Allowed,
    IReadOnlyList<RestrictionFinding> Refusals,
    IReadOnlyList<RestrictionFinding> Warnings);

/// <summary>
/// The start rule (doc 50 section 2.1). Egress restrictions apply when the instance has network access, and the mount
/// restriction when it has mounts; both are then always required to be <see cref="EnforcementLevel.Full"/> (a security
/// invariant, not a setting). Every other restriction follows the operator's <see cref="EnforcementMode"/>, which defaults to
/// <see cref="EnforcementMode.Warn"/>.
/// </summary>
public static class EnforcementStartRule
{
    /// <summary>Evaluates the start rule.</summary>
    /// <param name="report">The provider's report for the instance kind.</param>
    /// <param name="use">What the instance uses.</param>
    /// <param name="operatorModes">The operator's modes. A restriction not listed is <see cref="EnforcementMode.Warn"/>.</param>
    public static EnforcementStartDecision Evaluate(
        EnforcementReport report,
        InstanceUse use,
        IReadOnlyDictionary<EnforcedRestriction, EnforcementMode> operatorModes)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(use);
        ArgumentNullException.ThrowIfNull(operatorModes);

        var refusals = new List<RestrictionFinding>();
        var warnings = new List<RestrictionFinding>();

        foreach (var restriction in Enum.GetValues<EnforcedRestriction>())
        {
            if (!InUse(restriction, use))
            {
                continue;
            }

            if (report.LevelOf(restriction) == EnforcementLevel.Full)
            {
                continue;
            }

            var finding = report.Findings.TryGetValue(restriction, out var found)
                ? found
                : RestrictionFinding.None(restriction, "The report does not cover this restriction; treated as not enforced.");

            var required = IsInvariant(restriction) || operatorModes.GetValueOrDefault(restriction, EnforcementMode.Warn) == EnforcementMode.Refuse;
            (required ? refusals : warnings).Add(finding);
        }

        return new EnforcementStartDecision(refusals.Count == 0, refusals, warnings);
    }

    private static bool InUse(EnforcedRestriction restriction, InstanceUse use) =>
        restriction == EnforcedRestriction.MountsLimitedToDeclared ? use.HasMounts
        : IsEgress(restriction) ? use.NetworkEnabled
        : true;

    private static bool IsInvariant(EnforcedRestriction restriction) =>
        restriction == EnforcedRestriction.MountsLimitedToDeclared || IsEgress(restriction);

    private static bool IsEgress(EnforcedRestriction restriction) =>
        restriction is EnforcedRestriction.DefaultDenyEgress or EnforcedRestriction.ProxyOnlyPath or EnforcedRestriction.NoDirectDns;
}

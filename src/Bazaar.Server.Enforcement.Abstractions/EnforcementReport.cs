namespace Bazaar.Server.Enforcement;

/// <summary>
/// A provider's enforcement report for one instance kind (doc 50 section 2.1). A restriction with no finding reads as
/// <see cref="EnforcementLevel.None"/>, so a provider that forgets one can never look stronger than it is.
/// </summary>
public sealed class EnforcementReport
{
    /// <param name="providerKind">The provider's kind name, for example <c>windows_sandbox</c>.</param>
    /// <param name="instanceKind">The instance kind the report covers.</param>
    /// <param name="findings">One finding per restriction at most.</param>
    /// <exception cref="ArgumentException">A restriction appears twice.</exception>
    public EnforcementReport(string providerKind, string instanceKind, IEnumerable<RestrictionFinding> findings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceKind);
        ProviderKind = providerKind;
        InstanceKind = instanceKind;

        var byRestriction = new Dictionary<EnforcedRestriction, RestrictionFinding>();
        foreach (var finding in findings)
        {
            if (!byRestriction.TryAdd(finding.Restriction, finding))
            {
                throw new ArgumentException($"Restriction {finding.Restriction} is reported twice.", nameof(findings));
            }
        }

        Findings = byRestriction;
    }

    /// <summary>The provider's kind name.</summary>
    public string ProviderKind { get; }

    /// <summary>The instance kind this report covers.</summary>
    public string InstanceKind { get; }

    /// <summary>The findings, keyed by restriction. Restrictions with no finding are not in it; use <see cref="LevelOf"/>.</summary>
    public IReadOnlyDictionary<EnforcedRestriction, RestrictionFinding> Findings { get; }

    /// <summary>The level for one restriction. An absent restriction is <see cref="EnforcementLevel.None"/>.</summary>
    public EnforcementLevel LevelOf(EnforcedRestriction restriction) =>
        Findings.TryGetValue(restriction, out var finding) ? finding.Level : EnforcementLevel.None;

    /// <summary>
    /// The report a provider gets when it does not implement enforcement reporting: every restriction is
    /// <see cref="EnforcementLevel.None"/>, with the reason that nothing was reported.
    /// </summary>
    public static EnforcementReport Unreported(string providerKind, string instanceKind) =>
        new(
            providerKind,
            instanceKind,
            Enum.GetValues<EnforcedRestriction>().Select(r =>
                RestrictionFinding.None(r, "The provider does not report enforcement; treated as not enforced.")));
}

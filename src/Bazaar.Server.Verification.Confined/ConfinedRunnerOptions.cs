using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Verification.Confined;

/// <summary>
/// Settings for the confined runner (doc 17 "Confined runner"). Bound by hand from <c>Bazaar:Verification:Confined</c>. The shipped
/// defaults are the safe ones: the runner never takes a caller environment, and every restriction that is not Full is a warning except
/// the ones the start rule always requires (egress when a proxy path is on).
/// </summary>
public sealed class ConfinedRunnerOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Bazaar:Verification:Confined";

    /// <summary>The instance kind recorded in the enforcement report.</summary>
    public const string InstanceKind = "verification_build";

    /// <summary>
    /// False (the default) refuses any caller-supplied environment: secrets never enter the process environment (doc 17, C05), and the
    /// gate hands git a clone credential that way. A confined runner has no network for a clone anyway, so the verification of a local
    /// repository needs none.
    /// </summary>
    public bool AllowCallerEnvironment { get; set; }

    /// <summary>The operator's mode per restriction. A restriction not listed is <see cref="EnforcementMode.Warn"/>; <see cref="EnforcementMode.Refuse"/> makes a non-Full restriction block every run.</summary>
    public IDictionary<EnforcedRestriction, EnforcementMode> EnforcementModes { get; } = new Dictionary<EnforcedRestriction, EnforcementMode>();
}

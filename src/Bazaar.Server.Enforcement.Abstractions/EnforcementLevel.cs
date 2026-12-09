namespace Bazaar.Server.Enforcement;

/// <summary>
/// How completely a provider enforces one promised restriction (doc 50 section 2.1). A provider never reports
/// <see cref="Full"/> on trust: it is reported only when a start-time probe or read-back has passed.
/// </summary>
public enum EnforcementLevel
{
    /// <summary>Not enforced. The zero value, so an absent finding reads as not enforced.</summary>
    None = 0,

    /// <summary>Enforced with a named gap. The gap text is part of the report.</summary>
    Partial = 1,

    /// <summary>Enforced by the platform and verified by a passing start-time probe or read-back.</summary>
    Full = 2,
}

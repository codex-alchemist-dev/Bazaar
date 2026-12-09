namespace Bazaar.Server.Enforcement;

/// <summary>
/// One restriction's level, with the text that makes it honest. Build one with <see cref="Full"/>, <see cref="Partial"/> or
/// <see cref="None"/>; the factories refuse the input that would let a report overstate enforcement.
/// </summary>
public sealed class RestrictionFinding
{
    private RestrictionFinding(EnforcedRestriction restriction, EnforcementLevel level, string? probe, string? text)
    {
        Restriction = restriction;
        Level = level;
        Probe = probe;
        Text = text;
    }

    /// <summary>The restriction this finding is about.</summary>
    public EnforcedRestriction Restriction { get; }

    /// <summary>The level.</summary>
    public EnforcementLevel Level { get; }

    /// <summary>The start-time probe or read-back that passed. Set only for <see cref="EnforcementLevel.Full"/>.</summary>
    public string? Probe { get; }

    /// <summary>The named gap (<see cref="EnforcementLevel.Partial"/>) or the reason it is not enforced (<see cref="EnforcementLevel.None"/>). Null for Full.</summary>
    public string? Text { get; }

    /// <summary>A restriction enforced by the platform, verified by the probe <paramref name="probe"/> that passed at start.</summary>
    /// <exception cref="ArgumentException">The probe name is blank.</exception>
    public static RestrictionFinding Full(EnforcedRestriction restriction, string probe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(probe);
        return new RestrictionFinding(restriction, EnforcementLevel.Full, probe, null);
    }

    /// <summary>A restriction enforced with a named gap.</summary>
    /// <exception cref="ArgumentException">The gap text is blank.</exception>
    public static RestrictionFinding Partial(EnforcedRestriction restriction, string gap)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gap);
        return new RestrictionFinding(restriction, EnforcementLevel.Partial, null, gap);
    }

    /// <summary>A restriction that is not enforced, with the reason.</summary>
    /// <exception cref="ArgumentException">The reason is blank.</exception>
    public static RestrictionFinding None(EnforcedRestriction restriction, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new RestrictionFinding(restriction, EnforcementLevel.None, null, reason);
    }
}

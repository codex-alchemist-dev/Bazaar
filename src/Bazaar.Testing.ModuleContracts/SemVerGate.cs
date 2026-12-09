namespace Bazaar.Testing.ModuleContracts;

/// <summary>
/// The API version gate (doc 49 section 8, DECIDED): a breaking change needs a major bump, an additive change needs at
/// least a minor bump, and a member may be removed only after one earlier release marked it deprecated.
/// Returns one problem per violated rule; an empty list means the gate passes. Pure.
/// </summary>
public static class SemVerGate
{
    public static IReadOnlyList<string> Check(ApiSnapshot previous, ApiSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        var problems = new List<string>();
        var diff = ApiDiff.Compare(previous, current);

        if (current.Version.CompareTo(previous.Version) < 0)
        {
            problems.Add($"API version went backwards from {previous.Version} to {current.Version}.");
        }

        var majorBumped = current.Version.Major > previous.Version.Major;
        var minorBumped = majorBumped || current.Version.Minor > previous.Version.Minor;

        foreach (var member in diff.Removed)
        {
            if (!member.Deprecated)
            {
                problems.Add($"Removed '{member.Signature}' without a prior deprecation mark in {previous.Version}.");
            }
        }

        if (diff.Removed.Count > 0 && !majorBumped)
        {
            problems.Add($"Breaking change ({diff.Removed.Count} removed) needs a major bump: {previous.Version} to {current.Version} is not a major bump.");
        }

        if ((diff.Added.Count > 0 || diff.NewlyDeprecated.Count > 0) && !minorBumped)
        {
            problems.Add($"Additive change ({diff.Added.Count} added, {diff.NewlyDeprecated.Count} newly deprecated) needs at least a minor bump: {previous.Version} to {current.Version}.");
        }

        if (!diff.IsEmpty && current.Version.Equals(previous.Version))
        {
            problems.Add($"Surface changed but the version stayed at {current.Version}.");
        }

        return problems;
    }
}

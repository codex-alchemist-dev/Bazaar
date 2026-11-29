namespace Bazaar.Server.Knowledge.Health;

/// <summary>
/// The two project health thresholds (doc 25 <c>health.coverage_drop_points</c> and <c>health.build_failure_streak</c>).
/// The caller reads them from settings; the rules never read settings themselves.
/// </summary>
public sealed record HealthThresholds
{
    public HealthThresholds(int coverageDropPoints, int buildFailureStreak)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(coverageDropPoints);
        ArgumentOutOfRangeException.ThrowIfLessThan(buildFailureStreak, 1);

        CoverageDropPoints = coverageDropPoints;
        BuildFailureStreak = buildFailureStreak;
    }

    /// <summary>Coverage drop, in percentage points, that raises an alert.</summary>
    public int CoverageDropPoints { get; }

    /// <summary>Consecutive failing CI days that raise an alert.</summary>
    public int BuildFailureStreak { get; }

    /// <summary>The shipped defaults from <see cref="HealthDefaults"/>.</summary>
    public static HealthThresholds Defaults { get; } = new(
        HealthDefaults.CoverageDropPoints,
        HealthDefaults.BuildFailureStreak);
}

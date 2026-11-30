using Cdax.Settings;

namespace Bazaar.Server.Health;

/// <summary>
/// The health and metrics keys of doc 25 (settings table): <c>health.coverage_drop_points</c>, <c>health.build_failure_streak</c> and
/// <c>metrics.raw_retention_days</c>. The Health module owns them; the host's settings registry concatenates <see cref="All"/>.
/// </summary>
public static class HealthSettings
{
    // Bazaar registers the project level in BazaarSettingScopes; scope equality is by name.
    private static readonly SettingScope _projectScope = SettingScope.Parse("project");

    public static readonly SettingKey<int> CoverageDropPoints = new(
        "health.coverage_drop_points", HealthDefaults.CoverageDropPoints, _projectScope, SettingRole.Owner,
        "Coverage drop, in percentage points, that raises an alert. Compared only within one toolchain.",
        validate: Between(0, 100));

    public static readonly SettingKey<int> BuildFailureStreak = new(
        "health.build_failure_streak", HealthDefaults.BuildFailureStreak, _projectScope, SettingRole.Owner,
        "Consecutive failed builds that raise an alert.",
        validate: Between(1, 100));

    public static readonly SettingKey<int> MetricsRawRetentionDays = new(
        "metrics.raw_retention_days", 90, SettingScope.Install, SettingRole.Operator,
        "Days raw metric samples are kept before rollups replace them. Needs counsel review.",
        ApprovalTier.Tier2, validate: Between(1, 3650));

    public static IReadOnlyList<SettingDefinition> All { get; } = [CoverageDropPoints, BuildFailureStreak, MetricsRawRetentionDays];

    private static Func<int, string?> Between(int min, int max) =>
        value => value >= min && value <= max ? null : $"must be from {min} to {max}; got {value}.";
}

namespace Bazaar.Server.Alerts;

/// <summary>
/// The configured tiers (docs/design/96 section 4). Two to six tiers with unique keys and ranks. The top-ranked tier carries the floors:
/// it is never held back by a quiet window and never resolved by a producer's silence.
/// </summary>
public sealed class AlertTierRegistry
{
    public const int MinTiers = 2;
    public const int MaxTiers = 6;

    private readonly Dictionary<string, AlertTier> _byKey;

    public AlertTierRegistry(IEnumerable<AlertTier> tiers)
    {
        ArgumentNullException.ThrowIfNull(tiers);
        var list = tiers.OrderBy(t => t.Rank).ToList();
        if (list.Count is < MinTiers or > MaxTiers)
        {
            throw new ArgumentException($"Alert tiers must number {MinTiers} to {MaxTiers}.", nameof(tiers));
        }

        if (list.Select(t => t.Key).Distinct(StringComparer.Ordinal).Count() != list.Count
            || list.Select(t => t.Rank).Distinct().Count() != list.Count
            || list.Any(t => string.IsNullOrWhiteSpace(t.Key)))
        {
            throw new ArgumentException("Alert tier keys and ranks must be unique and keys non-empty.", nameof(tiers));
        }

        Tiers = list;
        _byKey = list.ToDictionary(t => t.Key, StringComparer.Ordinal);
    }

    /// <summary>The shipped default: green, yellow, red.</summary>
    public static AlertTierRegistry Default { get; } = new(
    [
        new AlertTier("green", 1, "Green", "Bazaar.brush.alert.green"),
        new AlertTier("yellow", 2, "Yellow", "Bazaar.brush.alert.yellow"),
        new AlertTier("red", 3, "Red", "Bazaar.brush.alert.red"),
    ]);

    /// <summary>Tiers from lowest to highest rank.</summary>
    public IReadOnlyList<AlertTier> Tiers { get; }

    public AlertTier Top => Tiers[^1];

    public AlertTier Get(string key) =>
        _byKey.TryGetValue(key, out var t) ? t : throw new AlertRuleException($"Unknown alert tier '{key}'.");

    public bool TryGet(string key, out AlertTier tier) => _byKey.TryGetValue(key, out tier!);

    public bool IsTop(string key) => string.Equals(key, Top.Key, StringComparison.Ordinal);
}

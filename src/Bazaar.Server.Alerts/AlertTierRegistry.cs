namespace Bazaar.Server.Alerts;

/// <summary>
/// The configured tiers (docs/design/96 section 4). Two to six tiers with unique keys and ranks. The top-ranked tier carries the floors:
/// it is never held back by a quiet window and never resolved by a producer's silence. The set can be replaced at run time
/// (<see cref="Replace"/>) when the operator changes <c>alerts.tiers</c>; readers see one whole set or the other.
/// </summary>
public sealed class AlertTierRegistry
{
    public const int MinTiers = 2;
    public const int MaxTiers = 6;

    private volatile TierSet _set;

    public AlertTierRegistry(IEnumerable<AlertTier> tiers)
    {
        _set = Build(tiers);
    }

    private static TierSet Build(IEnumerable<AlertTier> tiers)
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

        return new TierSet(list, list.ToDictionary(t => t.Key, StringComparer.Ordinal));
    }

    private sealed record TierSet(IReadOnlyList<AlertTier> Tiers, Dictionary<string, AlertTier> ByKey);

    /// <summary>
    /// The tier rows for a list of keys from <c>alerts.tiers</c>, lowest first: rank is the position, the display name is the key with
    /// a capital, and the theme token is <c>Bazaar.brush.alert.&lt;key&gt;</c> (the shipped three match their own rows exactly).
    /// </summary>
    public static IReadOnlyList<AlertTier> FromKeys(IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        return [.. keys.Select((key, i) => new AlertTier(key, i + 1, key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key[1..], "Bazaar.brush.alert." + key))];
    }

    /// <summary>A new registry with the shipped tiers. Unlike <see cref="Default"/> it may be replaced without touching other holders.</summary>
    public static AlertTierRegistry CreateShipped() => new(Default.Tiers);

    /// <summary>Swaps the whole tier set. Throws, and changes nothing, when the new set breaks the registry rules.</summary>
    public void Replace(IEnumerable<AlertTier> tiers) => _set = Build(tiers);

    /// <summary>The shipped default: green, yellow, red.</summary>
    public static AlertTierRegistry Default { get; } = new(
    [
        new AlertTier("green", 1, "Green", "Bazaar.brush.alert.green"),
        new AlertTier("yellow", 2, "Yellow", "Bazaar.brush.alert.yellow"),
        new AlertTier("red", 3, "Red", "Bazaar.brush.alert.red"),
    ]);

    /// <summary>Tiers from lowest to highest rank.</summary>
    public IReadOnlyList<AlertTier> Tiers => _set.Tiers;

    public AlertTier Top => _set.Tiers[^1];

    public AlertTier Get(string key) =>
        _set.ByKey.TryGetValue(key, out var t) ? t : throw new AlertRuleException($"Unknown alert tier '{key}'.");

    public bool TryGet(string key, out AlertTier tier) => _set.ByKey.TryGetValue(key, out tier!);

    public bool IsTop(string key) => string.Equals(key, Top.Key, StringComparison.Ordinal);
}

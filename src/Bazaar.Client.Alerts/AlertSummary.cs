using System.Globalization;

namespace Bazaar.Client.Alerts;

/// <summary>How many open alerts one tier holds.</summary>
public sealed record AlertTierCount(string TierKey, string TierName, int Rank, string ThemeToken, int Count);

/// <summary>
/// The figures for the start-screen tile and the pane header (docs/design/96 section 7): open alerts grouped by tier, highest first.
/// "Open" means not acknowledged and not snoozed, the same rule as the server's dashboard section.
/// </summary>
public sealed record AlertSummary(int Total, IReadOnlyList<AlertTierCount> ByTier)
{
    /// <summary>The line the fold rule uses on the server, for example "3 open: 1 Red, 2 Yellow". "No open alerts" when none.</summary>
    public string Line => Total == 0
        ? "No open alerts"
        : Total.ToString(CultureInfo.InvariantCulture) + " open: " + string.Join(", ", ByTier.Where(t => t.Count > 0).Select(t => $"{t.Count} {t.TierName}"));

    /// <summary>The tier of the most urgent open alert, or null when none is open.</summary>
    public AlertTierCount? Top => ByTier.FirstOrDefault(t => t.Count > 0);

    /// <summary>Groups the open items by tier, highest rank first. Tiers with no open alert are left out.</summary>
    public static AlertSummary From(IEnumerable<AlertItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var groups = items
            .Where(i => i.State == AlertItemState.Open)
            .GroupBy(i => i.TierKey, StringComparer.Ordinal)
            .Select(g =>
            {
                var first = g.First();
                return new AlertTierCount(g.Key, first.TierName, first.TierRank, first.ThemeToken, g.Count());
            })
            .OrderByDescending(t => t.Rank)
            .ThenBy(t => t.TierKey, StringComparer.Ordinal)
            .ToArray();
        return new AlertSummary(groups.Sum(g => g.Count), groups);
    }
}

/// <summary>
/// The theme brush keys for a tier (docs/design/96 section 4). The server names the tier's own token, for example
/// <c>Bazaar.brush.alert.red</c>. A theme that does not define it falls back to the health colours it already has, then to the primary
/// text colour. The tier word always shows too, so a missing colour costs nothing.
/// </summary>
public static class AlertTierTokens
{
    /// <summary>Last resort: the primary text brush every theme defines.</summary>
    public const string Fallback = "Bazaar.brush.color.text.primary";

    /// <summary>The keys to try in order: the tier's own token, a health colour of similar urgency, then <see cref="Fallback"/>.</summary>
    public static IReadOnlyList<string> Chain(string themeToken, string tierKey)
    {
        var chain = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(themeToken))
        {
            chain.Add(themeToken);
        }

        var health = tierKey switch
        {
            "green" => "healthy",
            "yellow" => "degraded",
            "red" => "failing",
            _ => null,
        };
        if (health is not null)
        {
            chain.Add($"Bazaar.brush.color.health.{health}.background");
        }

        chain.Add(Fallback);
        return chain;
    }
}

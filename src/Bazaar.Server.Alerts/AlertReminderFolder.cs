namespace Bazaar.Server.Alerts;

/// <summary>One line to post: a single alert, or a fold of several alerts reminded in the same GC in the same minute.</summary>
public sealed record AlertReminderLine(string Target, IReadOnlyList<Guid> AlertIds, IReadOnlyDictionary<string, int> CountByTier, bool IsSummary);

/// <summary>
/// Folds due reminders (docs/design/96 sections 6 and 7). Several alerts for one target (a GC or a recipient) become one summary line
/// that lists the ids and counts by tier; a recipient over the hourly cap also gets a summary. The top tier has its own, higher budget.
/// </summary>
public static class AlertReminderFolder
{
    public static IReadOnlyList<AlertReminderLine> Fold(
        IEnumerable<(AlertRecord Alert, string Target)> due,
        int normalBudget,
        int topBudget,
        AlertTierRegistry tiers)
    {
        ArgumentNullException.ThrowIfNull(due);
        ArgumentNullException.ThrowIfNull(tiers);
        var lines = new List<AlertReminderLine>();
        foreach (var group in due.GroupBy(d => d.Target, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var items = group.Select(g => g.Alert).OrderByDescending(a => tiers.Get(a.TierKey).Rank).ThenBy(a => a.OpenedAt).ToList();
            var top = items.Where(a => tiers.IsTop(a.TierKey)).ToList();
            var rest = items.Where(a => !tiers.IsTop(a.TierKey)).ToList();
            var singles = new List<AlertRecord>();
            singles.AddRange(top.Take(topBudget));
            singles.AddRange(rest.Take(Math.Max(0, normalBudget)));
            var overflow = items.Except(singles).ToList();

            if (singles.Count == 1 && overflow.Count == 0)
            {
                lines.Add(Line(group.Key, singles, false));
                continue;
            }

            // More than one alert, or alerts over budget: one summary for everything, so a GC gets a single line.
            lines.Add(Line(group.Key, items, true));
        }

        return lines;
    }

    private static AlertReminderLine Line(string target, IReadOnlyList<AlertRecord> alerts, bool summary) =>
        new(target, alerts.Select(a => a.AlertId).ToList(),
            alerts.GroupBy(a => a.TierKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), summary);
}

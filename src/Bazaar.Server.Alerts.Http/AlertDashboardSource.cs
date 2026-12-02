using System.Globalization;
using Bazaar.Server.Dashboard;

namespace Bazaar.Server.Alerts.Http;

/// <summary>
/// The start-screen "Open alerts" section (docs/design/96 section 7): one count per tier, highest tier first, for alerts still Open
/// (not acknowledged, not snoozed). Counts only, never text (doc 27). Only the owner sees it, matching the alert routes, and the section
/// is left out when nothing is open so a calm install shows no tile.
/// </summary>
public sealed class AlertDashboardSource(IAlertStore? store, AlertTierRegistry tiers) : IDashboardSectionSource
{
    public const string Id = "alerts";
    public const string Title = "Open alerts";
    private const int _maxLive = 500;

    public string SectionId => Id;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (store is null || !viewer.IsOwner)
        {
            return null;
        }

        var live = await store.ListLiveAsync(_maxLive, ct).ConfigureAwait(false);
        var open = live.Where(a => a.State == AlertState.Open).ToArray();
        if (open.Length == 0)
        {
            return null;
        }

        var items = tiers.Tiers.Reverse()
            .Select(t => new DashboardItem(t.DisplayName, open.Count(a => string.Equals(a.TierKey, t.Key, StringComparison.Ordinal)).ToString(CultureInfo.InvariantCulture)))
            .ToArray();
        return new DashboardSectionResult(Title, items);
    }
}

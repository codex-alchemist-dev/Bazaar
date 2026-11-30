using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.Alerts;

namespace Bazaar.Server.OpsPorts;

/// <summary>
/// The TUI's open-alerts port over the Alert module's store (docs/design/96 section 7, doc 58). The TUI is its own process with the
/// operator's database reference, so it reads the store directly and read-only, the way it reads the audit log. It lists only alerts
/// still Open (not acknowledged, not snoozed), most urgent first, and carries identifiers and tier words only. A tier key the registry
/// does not know shows as its own key at the lowest-but-one rank, so an unknown tier never reads as green.
/// </summary>
public sealed class StoreOpsAlertSource(IAlertStore store, AlertTierRegistry tiers) : IOpsAlertSource
{
    public async Task<IReadOnlyList<OpsAlert>> ReadOpenAsync(int limit, CancellationToken ct = default)
    {
        var live = await store.ListLiveAsync(Math.Clamp(limit, 1, 500), ct).ConfigureAwait(false);
        var top = tiers.Top.Rank;
        return
        [
            .. live
                .Where(a => a.State == AlertState.Open)
                .Select(a => tiers.TryGet(a.TierKey, out var tier)
                    ? new OpsAlert(a.AlertId.ToString("D"), tier.Key, tier.DisplayName, tier.Rank, top, a.Kind, a.OpenedAt)
                    : new OpsAlert(a.AlertId.ToString("D"), a.TierKey, a.TierKey, Math.Max(2, top - 1), top, a.Kind, a.OpenedAt))
                .OrderByDescending(a => a.TierRank)
                .ThenBy(a => a.OpenedAt),
        ];
    }
}

/// <summary>The port when no Alert module store is composed: no alerts, no error.</summary>
public sealed class NoOpsAlertSource : IOpsAlertSource
{
    public static NoOpsAlertSource Instance { get; } = new();

    public Task<IReadOnlyList<OpsAlert>> ReadOpenAsync(int limit, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OpsAlert>>([]);
}

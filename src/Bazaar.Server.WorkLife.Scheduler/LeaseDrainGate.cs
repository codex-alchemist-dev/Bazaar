using Bazaar.Server.Agents.Data;
using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Scheduler;

/// <summary>
/// The drain gate for a host that runs agent turns (docs/design/09, "Drain"): DRAINING ends when the agent holds no live turn lease,
/// so a shift that ends mid-turn lets the turn finish before the agent rests. The checklist turn itself (handover note, daily plan,
/// doc 09 WP5) is not built; this is its first step, "park or finish in-flight work".
/// </summary>
public sealed class LeaseDrainGate(ILeaseStore leases, TimeProvider time) : IDrainGate
{
    /// <inheritdoc />
    public async ValueTask<bool> IsDrainCompleteAsync(Guid agentId, CancellationToken ct)
    {
        var lease = await leases.GetAsync(agentId, ct).ConfigureAwait(false);
        return lease is null || lease.ExpiresAt <= time.GetUtcNow();
    }
}

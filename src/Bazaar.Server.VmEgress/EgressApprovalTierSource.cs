using Cdax.Settings;

namespace Bazaar.Server.VmEgress;

/// <summary>
/// The approval tier an allowlist growth needs now (doc 16 <c>vm.egress.allowlist_change_approval</c>). Read at each growth request, so an
/// operator's change applies to the next request. Tighten-only: never below the floor and never below the configured tier.
/// </summary>
public interface IEgressApprovalTierSource
{
    /// <summary>The tier for the next growth request.</summary>
    Task<int> GetApprovalTierAsync(CancellationToken ct);
}

/// <summary>Uses the configured tier only. The fallback when no settings store is registered.</summary>
public sealed class OptionsEgressApprovalTierSource(VmEgressOptions options) : IEgressApprovalTierSource
{
    /// <inheritdoc />
    public Task<int> GetApprovalTierAsync(CancellationToken ct) => Task.FromResult(options.EffectiveApprovalTier);
}

/// <summary>
/// Reads <c>vm.egress.allowlist_change_approval</c> from the settings registry. A stored value below the floor is clamped to the floor; a stored
/// value above the configured tier applies. If the read fails, the configured tier is used (the shipped floor unless the operator configured
/// a stricter one), so a store outage never loosens the approval.
/// </summary>
public sealed class StoreEgressApprovalTierSource(ISettingStore store, VmEgressOptions options) : IEgressApprovalTierSource
{
    /// <inheritdoc />
    public async Task<int> GetApprovalTierAsync(CancellationToken ct)
    {
        var configured = options.EffectiveApprovalTier;
        try
        {
            var stored = await store.GetAsync(VmEgressSettings.AllowlistChangeApproval, cancellationToken: ct).ConfigureAwait(false);
            return Math.Max(configured, Math.Max(stored, VmEgressOptions.ApprovalTierFloor));
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Reading failed: keep the configured tier rather than guess. The read error is not logged here, because it may carry store detail.
            return configured;
        }
    }
}

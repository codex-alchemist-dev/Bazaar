using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Security;

/// <summary>Registration for the durable owner approvals (doc 15, "Approval flow"): the store, the service and the enqueue port.</summary>
public static class OwnerApprovalsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ApprovalService"/>, the per-agent request cap bucket store and the <see cref="IOwnerApprovalEnqueuer"/>.
    /// The <see cref="IApprovalStore"/> is not registered here: the durable store is the provider's
    /// (<c>AddBazaarOwnerApprovalsPostgres</c> in <c>Bazaar.Server.Security.Postgres</c>), and the host registers one. Every
    /// registration is TryAdd, so a host or a test can substitute one first.
    /// </summary>
    /// <remarks>
    /// Without a registered store, the store, and so the enqueuer and the service, cannot be resolved: the host fails closed. The
    /// default bucket store is in memory, so request counts restart with the process; this is the same store the policy engine uses
    /// today.
    /// </remarks>
    public static IServiceCollection AddBazaarOwnerApprovals(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRateBucketStore, InMemoryRateBucketStore>();
        services.TryAddSingleton(new ApprovalOptions());
        services.TryAddSingleton<IPendingApprovalLister>(sp => sp.GetRequiredService<IApprovalStore>() as IPendingApprovalLister
            ?? throw new InvalidOperationException("The registered approval store cannot list pending approvals."));
        services.TryAddSingleton<ApprovalService>();
        // The general tool dispatcher's grant lookup (doc 15). A store that cannot search by hash leaves the broker unresolved, and the
        // dispatcher then keeps a Tier 2 call at PendingApproval.
        services.TryAddSingleton<IApprovalGrantLookup>(sp => sp.GetRequiredService<IApprovalStore>() as IApprovalGrantLookup
            ?? throw new InvalidOperationException("The registered approval store cannot look an approval up by hash."));
        services.TryAddSingleton<IToolGrantBroker>(sp => new ApprovalServiceToolGrantBroker(sp.GetRequiredService<ApprovalService>(), sp.GetRequiredService<IApprovalGrantLookup>(), sp.GetService<IApprovalNotifier>()));
        return services.AddOwnerApprovalEnqueue();
    }
}

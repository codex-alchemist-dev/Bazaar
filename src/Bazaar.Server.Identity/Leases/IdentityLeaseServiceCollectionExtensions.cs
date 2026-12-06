using Bazaar.Degradation;
using Bazaar.Server.Identity;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Leases;

/// <summary>Registers the credential lease store and the <see cref="IIdentityService"/> with safe defaults.</summary>
public static class IdentityLeaseServiceCollectionExtensions
{
    /// <summary>
    /// Adds <see cref="IdentityOptions"/>, the fail-closed lease store default (no in-memory fallback, owner 2026-12-06), <see cref="NoAccessApprovals"/> and
    /// <see cref="IIdentityService"/> (all with TryAdd). The host must supply <see cref="IAgentStateReader"/>,
    /// <see cref="ICredentialDirectory"/> and <see cref="IIdentityAudit"/>. Nothing is wired into the host here.
    /// </summary>
    public static IServiceCollection AddBazaarIdentityLeases(this IServiceCollection services, Action<IdentityOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<IdentityOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IdentityOptions>(sp => sp.GetRequiredService<IOptions<IdentityOptions>>().Value);
        services.TryAddSingleton<ICredentialLeaseStore>(sp => new UnavailableCredentialLeaseStore(IdentityLeaseDegradation.Report(sp, "lease-store")));
        services.TryAddSingleton<IAccessApprovalSource, NoAccessApprovals>();
        // The audit sink and the approval queue bind here, not in the host. Both resolve their ports lazily or on first use, so a host
        // without an audit log or approval store fails closed (no lease, no Tier 2) instead of handing out leases unrecorded.
        services.TryAddSingletonOrUnavailable<IIdentityAudit>(
            "identity",
            "audit",
            [typeof(IAuditLog)],
            sp => new AuditLogIdentityAudit(sp.GetRequiredService<IAuditLog>(), sp.GetRequiredService<TimeProvider>()),
            part => new UnavailableIdentityAudit(part));
        services.TryAddSingleton(sp => new OwnerApprovalFiler(
            () => sp.GetService<IOwnerApprovalEnqueuer>(),
            () => sp.GetService<IApprovalStore>(),
            sp.GetRequiredService<ICredentialLeaseStore>(),
            sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IIdentityService>(sp => new IdentityService(
            sp.GetRequiredService<IdentityOptions>(),
            sp.GetRequiredService<IAgentStateReader>(),
            sp.GetRequiredService<ICredentialDirectory>(),
            sp.GetRequiredService<ICredentialLeaseStore>(),
            sp.GetRequiredService<IIdentityAudit>(),
            sp.GetRequiredService<IAccessApprovalSource>(),
            sp.GetRequiredService<TimeProvider>(),
            tierFor: null,
            observers: sp.GetServices<ILeaseObserver>(),
            logger: sp.GetService<ILogger<IdentityService>>(),
            approvalQueue: sp.GetRequiredService<OwnerApprovalFiler>()));

        return services;
    }
}

/// <summary>
/// Stands in for the identity audit when the audit log is not installed. Every append fails, so no lease is handed out unrecorded:
/// the identity service fails closed.
/// </summary>
internal sealed class UnavailableIdentityAudit(DegradedPart part) : IIdentityAudit
{
    public Task AppendAsync(string kind, string payloadJson, CancellationToken ct) => Task.FromException(new PartUnavailableException(part));
}

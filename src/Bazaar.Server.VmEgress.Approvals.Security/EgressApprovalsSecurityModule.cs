using Bazaar.Degradation;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.Approvals.Security;

/// <summary>
/// Composition for the approvals-service adapters of the egress gate. The host registers <c>ApprovalService</c>, <c>IApprovalStore</c>
/// and <see cref="IAgentSessionTaintReader"/>; a missing one fails at call time and the gate denies.
/// </summary>
public static class EgressApprovalsSecurityModule
{
    /// <summary>
    /// Replaces the unavailable port and taint-reader defaults with the approvals-service adapters. Order-independent with
    /// <c>AddBazaarVmEgressApprovals</c>, which only adds its defaults when none is registered.
    /// </summary>
    public static IServiceCollection AddBazaarVmEgressApprovalsSecurity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        // Both lookups are lazy, so a host without security still starts. A missing approvals service makes every request and consume
        // throw PartUnavailableException (the gate denies), and a missing taint reader makes every taint read throw.
        const string module = "vm-egress-approvals-security";
        services.AddDegradationNeed(module, "approval-port", typeof(ApprovalService), typeof(IApprovalStore));
        services.AddDegradationNeed(module, "taint-reader", typeof(IAgentSessionTaintReader));
        services.Replace(ServiceDescriptor.Singleton<IEgressApprovalPort>(sp => new ApprovalServiceEgressApprovalPort(
            () => sp.GetOptional<ApprovalService>(module, "approval-port")
                ?? throw new PartUnavailableException(new DegradedPart(module, "approval-port", [nameof(ApprovalService)])),
            () => sp.GetOptional<IApprovalStore>(module, "approval-port")
                ?? throw new PartUnavailableException(new DegradedPart(module, "approval-port", [nameof(IApprovalStore)])),
            sp.GetRequiredService<TimeProvider>())));
        services.Replace(ServiceDescriptor.Singleton<IEgressTaintReader>(sp =>
            new AgentTaintReader(sp.GetOptional<IAgentSessionTaintReader>(module, "taint-reader"))));
        // The same reader serves the egress decider (doc 16 WP9): without a session taint reader every decision throws and is refused.
        services.Replace(ServiceDescriptor.Singleton<IEgressRequestTaintSource>(sp =>
            new AgentTaintReader(sp.GetOptional<IAgentSessionTaintReader>(module, "taint-reader"))));
        return services;
    }
}

using Bazaar.Server.VmEgress.Enforcers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.HyperV;

/// <summary>Composition for the Hyper-V egress enforcer. Order-independent with <c>AddBazaarVmEgress</c>, which only adds its unavailable default when none is registered.</summary>
public static class HyperVEgressModule
{
    /// <summary>
    /// Replaces the <c>IEgressEnforcer</c> slot with the Hyper-V enforcer. Without a resolver (see <see cref="EgressEnforcerPorts.ResolveTarget"/>)
    /// the slot holds the <c>UnavailableEgressEnforcer</c>, so egress is never reported as in place. This module makes no OS check; it is composed
    /// by the host that runs on Windows.
    /// </summary>
    public static IServiceCollection AddBazaarVmEgressHyperV(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        EgressEnforcerPorts.AddSharedRunners(services);
        services.Replace(ServiceDescriptor.Singleton<IEgressEnforcer>(sp =>
        {
            var resolver = EgressEnforcerPorts.ResolveTarget(sp);
            return resolver is null
                ? new UnavailableEgressEnforcer()
                : new HyperVEgressEnforcer(resolver, sp.GetRequiredService<IHostCommandRunner>());
        }));
        return services;
    }
}

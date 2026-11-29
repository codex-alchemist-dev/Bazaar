using Bazaar.Server.VmEgress.Enforcers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.Nftables;

/// <summary>Composition for the nftables egress enforcer. Order-independent with <c>AddBazaarVmEgress</c>, which only adds its unavailable default when none is registered.</summary>
public static class NftablesEgressModule
{
    /// <summary>
    /// Replaces the <c>IEgressEnforcer</c> slot with the nftables enforcer, and registers the default <c>nft</c> root runner unless the host
    /// supplies one. Without a resolver (see <see cref="EgressEnforcerPorts.ResolveTarget"/>) the slot holds the <c>UnavailableEgressEnforcer</c>,
    /// so egress is never reported as in place. This module makes no OS check; it is composed by the host that runs on Linux.
    /// </summary>
    public static IServiceCollection AddBazaarVmEgressNftables(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        EgressEnforcerPorts.AddSharedRunners(services);
        services.TryAddSingleton<IRootCommandRunner>(sp => new NftRootCommandRunner(sp.GetRequiredService<IHostCommandRunner>()));
        services.Replace(ServiceDescriptor.Singleton<IEgressEnforcer>(sp =>
        {
            var resolver = EgressEnforcerPorts.ResolveTarget(sp);
            return resolver is null
                ? new UnavailableEgressEnforcer()
                : new NftablesEgressEnforcer(resolver, sp.GetRequiredService<IRootCommandRunner>());
        }));
        return services;
    }
}

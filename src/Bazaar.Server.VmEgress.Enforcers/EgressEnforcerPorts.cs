using Bazaar.Server.VmTransport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.Enforcers;

/// <summary>
/// Shared plumbing for the egress enforcer provider modules (doc 16 WP9, layer 1; PROPOSED). Each provider (the Hyper-V one, the nftables
/// one) is its own module that replaces the single <c>IEgressEnforcer</c> slot; this class holds only what they have in common. It names
/// no provider and makes no OS check: the provider that is composed decides what runs.
/// </summary>
public static class EgressEnforcerPorts
{
    /// <summary>
    /// The agent-to-VM port a provider needs. An explicit <see cref="IEgressTargetResolver"/> wins. Otherwise the VM store port, when the host
    /// composed one (the transport module's default knows no VMs, so it fails closed), gives the resolver. Neither: null, and the provider stays
    /// the <c>UnavailableEgressEnforcer</c>.
    /// </summary>
    public static IEgressTargetResolver? ResolveTarget(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.GetService<IEgressTargetResolver>()
            ?? (services.GetService<IAgentVmLookup>() is { } lookup ? new LookupEgressTargetResolver(lookup) : null);
    }

    /// <summary>Registers the host-command runner every provider shares, unless the host registered its own.</summary>
    public static void AddSharedRunners(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IHostCommandRunner>(_ => new ProcessHostCommandRunner());
    }
}

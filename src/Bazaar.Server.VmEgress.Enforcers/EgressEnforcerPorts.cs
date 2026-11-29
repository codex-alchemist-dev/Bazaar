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
    /// The agent-to-VM port a provider needs. Only an explicit <see cref="IEgressTargetResolver"/> enables a provider's enforcer. The host supplies
    /// it (doc 16 WP9: "the host supplies that port"), and until it does the provider stays the <c>UnavailableEgressEnforcer</c>, so egress
    /// keeps failing closed. The VM store port alone does not count: that would turn enforcement on without a decision to do so.
    /// </summary>
    public static IEgressTargetResolver? ResolveTarget(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return services.GetService<IEgressTargetResolver>();
    }

    /// <summary>Registers the host-command runner every provider shares, unless the host registered its own.</summary>
    public static void AddSharedRunners(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IHostCommandRunner>(_ => new ProcessHostCommandRunner());
    }
}

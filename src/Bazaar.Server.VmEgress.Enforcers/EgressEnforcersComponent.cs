using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmEgress.Enforcers;

/// <summary>
/// The shared plumbing of the egress enforcer providers as a Bazaar Component (doc 16 WP9, layer 1; PROPOSED): the host-command runner and the
/// agent-to-VM target resolver over the VM store. It holds no provider and makes no OS check; the Hyper-V and nftables enforcers are their own components.
/// </summary>
public sealed class EgressEnforcersComponent : ICdaxModule
{
    /// <summary>The manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-egress-enforcers",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vm-egress"],
        Provides: ["vm-egress:enforcer-ports"],
        // The agent-to-VM lookup (IAgentVmLookup) is the VM transport's; without it the target resolver is absent and egress stays off.
        SoftDependsOn: ["vm-transport"],
        Description: "Shared host-command runner and agent-to-VM target resolver for the egress enforcer providers.",
        Tags: ["vm", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarVmEgressTargetResolver();
    }
}

/// <summary>Registration of the shared enforcer ports.</summary>
public static class EgressEnforcersRegistration
{
    /// <summary>
    /// Registers the host-command runner and, unless the host registered its own, the <see cref="LookupEgressTargetResolver"/> over the VM store port.
    /// Registering the resolver is the decision that turns a composed provider's enforcer on; without it egress stays unavailable (fail closed).
    /// </summary>
    public static IServiceCollection AddBazaarVmEgressTargetResolver(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        EgressEnforcerPorts.AddSharedRunners(services);
        // Built only when the VM lookup (vm-transport, a soft dependency) is registered. Without it the resolver is null and the enforcers stay off.
        services.TryAddSingletonOrNull<IEgressTargetResolver>(
            "vm-egress-enforcers",
            "target-resolver",
            [typeof(VmTransport.IAgentVmLookup)],
            sp => new LookupEgressTargetResolver(sp.GetRequiredService<VmTransport.IAgentVmLookup>()));
        return services;
    }
}

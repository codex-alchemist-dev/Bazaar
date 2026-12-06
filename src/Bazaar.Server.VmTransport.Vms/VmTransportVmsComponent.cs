using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.Vms.Environments;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmTransport.Vms;

/// <summary>
/// The adapter that gives the guest transport its view of the VM store (doc 16 "Channel directory" and "Channel opener"). It registers the VM
/// lookup (<see cref="IAgentVmLookup"/>) over the environment repository, and the open targets (<see cref="IGuestOpenTargets"/>) over the repository
/// and the guest nonce ledger. Both replace the transport's fail-closed defaults ("no VMs"), whichever component runs first. Without the
/// repository the lookup stays the default; without the ledger or the repository the open targets are empty, so the opener opens nothing.
/// </summary>
public sealed class VmTransportVmsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-transport-vms",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        // The repository comes from vms-postgres (read through the vms module's port) and the ledger from vm-guest-nonce; the transport owns the ports replaced.
        SoftDependsOn: ["vms", "vms-postgres", "vm-guest-nonce", "vm-transport"],
        Provides: ["feature:vm-transport-vms"],
        Description: "Adapter that gives the guest transport the VM lookup and the running-VM open targets over the VM store and the nonce ledger.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // Decided when first resolved, so the result does not depend on component order. Replace: the transport registers "no VMs" by TryAdd.
        services.Replace(ServiceDescriptor.Singleton<IAgentVmLookup>(sp => sp.GetService<IEnvironmentRepository>() is { } repository
            ? new RepositoryAgentVmLookup(repository)
            : new NoAgentVmLookup()));
        services.Replace(ServiceDescriptor.Singleton<IGuestOpenTargets>(sp =>
            sp.GetService<IEnvironmentRepository>() is { } repository && sp.GetService<IGuestNonceLedger>() is { } ledger
                ? new RunningVmGuestOpenTargets(new RepositoryRunningVmSource(repository), ledger)
                : new NoGuestOpenTargets()));
    }
}

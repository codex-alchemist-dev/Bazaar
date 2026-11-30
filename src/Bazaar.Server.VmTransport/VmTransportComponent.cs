using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmTransport;

/// <summary>
/// The guest transport component (doc 16 WP7). It registers the channel factory, registry, directory and registrar (<c>AddBazaarVmTransport</c>)
/// and the channel opener, which idles until a listener (the OS transport provider component) and the open targets (<c>vm-transport-vms</c>)
/// exist. The VM lookup defaults to "no VMs" until <c>vm-transport-vms</c> replaces it.
/// </summary>
public sealed class VmTransportComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-transport",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:vm-transport"],
        Description: "Guest transport layer for agent VMs; each hypervisor's transport plugs in beneath it.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarVmTransport();
        services.AddBazaarVmGuestOpener();
    }
}

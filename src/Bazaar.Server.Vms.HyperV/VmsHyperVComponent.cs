using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vms.HyperV;

/// <summary>
/// The VmsHyperVComponent component: its manifest, and the registration of its backend under <see cref="VmBackendKeys.HyperV"/> when its configuration section is set.
/// The router is built after every component has registered (<see cref="VmBackendComposition.AddBazaarVmBackendRouter"/>).
/// </summary>
public sealed class VmsHyperVComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms-hyperv",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["vms"],
        Provides: ["feature:vms-hyperv"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (HyperVBackendFactory.TryCreate(configuration) is { } backend)
        {
            services.AddVmBackend(VmBackendKeys.HyperV, _ => backend);

            // The guest peer id the transport uses for a Hyper-V guest (the hypervisor's VM GUID). The port is single, so TryAdd: a host that
            // registered its own resolver first keeps it.
            services.TryAddSingleton<IGuestPeerIdResolver>(new HyperVGuestPeerIds(backend.Host));
        }
    }
}

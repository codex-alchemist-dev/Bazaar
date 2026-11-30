using Bazaar.Server.Modules.Health;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmGuestNonce;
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
        Provides: ["feature:vms-hyperv"],
        Description: "Hyper-V backend for agent VMs, registered when its configuration section is set.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        if (HyperVBackendFactory.TryCreate(configuration) is { } backend)
        {
            services.AddVmBackend(VmBackendKeys.HyperV, _ => backend);

            // The guest link (doc 16 "Guest nonce"): the peer id the transport uses for a Hyper-V guest (the hypervisor's VM GUID) and the nonce
            // delivery. The delivery refuses unless the operator allows a transient Guest Service Interface (see HyperVGuestNonceDelivery).
            var allow = bool.TryParse(configuration.GetSection(HyperVBackendFactory.SectionName)["AllowGuestServiceForNonce"], out var flag) && flag;
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IBackendGuestPeerIds>(new HyperVGuestPeerIds(backend.Host)));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IGuestNonceDelivery>(new HyperVNonceDeliveryAdapter(new HyperVGuestNonceDelivery(backend.Host, allow))));
        }
    }
}

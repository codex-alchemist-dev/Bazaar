using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Kvm.Virsh;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vms.Kvm;

/// <summary>
/// The VmsKvmComponent component: its manifest, and the registration of its backend under <see cref="VmBackendKeys.Kvm"/> when its configuration section is set.
/// The router is built after every component has registered (<see cref="VmBackendComposition.AddBazaarVmBackendRouter"/>).
/// </summary>
public sealed class VmsKvmComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms-kvm",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["vms"],
        Provides: ["feature:vms-kvm"],
        Description: "KVM backend for agent VMs, registered when its configuration section is set.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        if (KvmBackendFactory.TryCreate(configuration) is { } backend)
        {
            services.AddVmBackend(VmBackendKeys.Kvm, _ => backend);

            // The guest link: delivery and peer id share the backend's own virsh settings.
            var uri = configuration.GetSection(KvmBackendFactory.SectionName)["ConnectionUri"];
            var options = string.IsNullOrWhiteSpace(uri) ? "qemu:///system" : uri;
            var runner = new ProcessKvmCommandRunner();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IGuestNonceDelivery>(new KvmNonceDeliveryAdapter(new KvmGuestNonceDelivery(runner, options))));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IBackendGuestPeerIds>(
                new KvmGuestPeerIds(new VirshKvmHost(runner, new VirshKvmOptions(configuration.GetSection(KvmBackendFactory.SectionName)["VmDirectory"]!, options)))));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IVmNetworkIsolation>(new KvmNetworkIsolation()));
        }
    }
}

using Bazaar.Server.Vms.Lifecycle;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        ArgumentNullException.ThrowIfNull(configuration);

        if (KvmBackendFactory.TryCreate(configuration) is { } backend)
        {
            services.AddVmBackend(VmBackendKeys.Kvm, _ => backend);
        }
    }
}

using Bazaar.Server.Modules.Health;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Lifecycle;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Vms.WindowsSandbox;

/// <summary>
/// The VmsWindowsSandboxComponent component: its manifest, and the registration of its backend under <see cref="VmBackendKeys.WindowsSandbox"/> when its configuration section is set.
/// The router is built after every component has registered (<see cref="VmBackendComposition.AddBazaarVmBackendRouter"/>).
/// </summary>
public sealed class VmsWindowsSandboxComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vms-windows-sandbox",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["vms"],
        Provides: ["feature:vms-windows-sandbox"],
        Description: "Windows Sandbox backend for agent VMs, registered when its configuration section is set.",
        Tags: ["vm", "infrastructure"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        if (WindowsSandboxBackendFactory.TryCreate(configuration) is { } backend)
        {
            services.AddVmBackend(VmBackendKeys.WindowsSandbox, _ => backend);
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IVmNetworkIsolation>(new WindowsSandboxNetworkIsolation(WindowsSandboxBackendFactory.NetworkingOf(configuration))));
        }
    }
}

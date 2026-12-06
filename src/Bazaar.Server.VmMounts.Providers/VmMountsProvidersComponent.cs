using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmMounts.Providers;

/// <summary>
/// The mount providers adapter component (doc 16 WP8). It registers the host-side ports of the scoped-mount module
/// (<c>AddBazaarVmMountProviders</c>) only when <c>VmMounts:AgentsRoot</c> is set, the same condition that makes <c>vm-mounts</c> compose its
/// manager, so an unconfigured host registers no provider and no canary sink.
/// </summary>
public sealed class VmMountsProvidersComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-mounts-providers",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        SoftDependsOn: ["security", "vm-mounts", "vm-transport"],
        Provides: ["feature:vm-mounts-providers"],
        Description: "Mount providers for VM folder shares, with the guest channel adapter and the canary sink that audits and contains.",
        Tags: ["vm", "storage"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (VmMountsRegistration.IsConfigured(configuration))
        {
            services.AddBazaarVmMountProviders();
        }
    }
}

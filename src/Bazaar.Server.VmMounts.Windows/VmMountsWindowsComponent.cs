using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmMounts.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmMounts.Windows;

/// <summary>
/// The Windows hard-link probe as a Bazaar Component (doc 16, "Hard-link probes"; PROPOSED). It replaces the fail-closed default
/// <c>IHardLinkProbe</c> of <c>vm-mounts</c> with <see cref="WindowsHardLinkProbe"/> on Windows and registers nothing on another system.
/// </summary>
public sealed class VmMountsWindowsComponent : ICdaxModule
{
    /// <summary>The manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-mounts-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["vm-mounts"],
        Provides: ["vm-mounts:hard-link-probe:windows"],
        Description: "Windows hard-link probe for scoped VM mounts; registers nothing on other systems.",
        Tags: ["vm", "security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Replace, so the probe wins whichever of the two components registers first (vm-mounts adds its default with TryAdd).
        services.Replace(ServiceDescriptor.Singleton<IHardLinkProbe, WindowsHardLinkProbe>());
    }
}

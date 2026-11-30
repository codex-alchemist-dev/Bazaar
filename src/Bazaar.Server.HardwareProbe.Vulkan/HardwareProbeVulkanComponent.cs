using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.HardwareProbe.Vulkan;

/// <summary>
/// The Vulkan hardware facet provider as a Bazaar Component (doc 74 section 4). It registers the facet provider over
/// <see cref="IVulkanDeviceSource"/>. Without a registered source it contributes a degraded note and no facts. The host composes the
/// adapter over the existing Vulkan probe.
/// </summary>
public sealed class HardwareProbeVulkanComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe-vulkan",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["hardware-probe"],
        Provides: ["feature:hardware-probe-vulkan"],
        EnabledByDefault: false,
        Description: "Vulkan GPU facts for the hardware probe: device name, type, API version and mesh shader support, through a port over the existing Vulkan probe.",
        Tags: ["hardware", "provider", "gpu"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IHardwareFacetProvider>(sp =>
            new VulkanHardwareProvider(sp.GetService<IVulkanDeviceSource>() ?? new MissingVulkanSource()));
    }

    private sealed class MissingVulkanSource : IVulkanDeviceSource
    {
        public VulkanSnapshot Read() => new(false, "no Vulkan device source is registered", []);
    }
}

using Bazaar.Client.Constellation;
using Bazaar.Constellation.Vulkan;
using Cdax.Constellation.Renderer;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Client.Windows.Constellation;

/// <summary>
/// Composes the Windows head's GPU path for the Constellation pane (doc 19, owner 2026-10-30: Vulkan on every client): the Vulkan
/// backend from <see cref="BazaarConstellationVulkanServiceCollectionExtensions.AddBazaarConstellationVulkan"/> plus the Win32 child
/// window it draws into. The pane runs the capability check and keeps the Skia path when no device or window is usable (owner,
/// 2026-11-01). The variable <c>BAZAAR_CONSTELLATION_SKIA=1</c> forces Skia.
/// </summary>
public static class WindowsConstellationGpu
{
    /// <summary>The environment variable that makes the pane use Skia regardless of the GPU.</summary>
    public const string SkiaVariable = "BAZAAR_CONSTELLATION_SKIA";

    /// <summary>Builds the options the head passes to <c>PaneModuleContext.With</c>.</summary>
    public static ConstellationGpuOptions Create(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var services = new ServiceCollection().AddBazaarConstellationVulkan().BuildServiceProvider();
        // A renderer attaches to one window, so every view gets its own instance from the registered factory.
        return new ConstellationGpuOptions(
            services.GetRequiredService<Func<IConstellationRenderer>>(),
            () => new Win32ConstellationHost(),
            string.Equals(environment(SkiaVariable), "1", StringComparison.Ordinal));
    }

    /// <summary>The renderer the container resolves, for composition tests.</summary>
    internal static IConstellationRenderer Resolve() => new ServiceCollection().AddBazaarConstellationVulkan().BuildServiceProvider().GetRequiredService<IConstellationRenderer>();
}

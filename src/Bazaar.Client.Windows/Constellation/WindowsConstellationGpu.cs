using Bazaar.Client.Constellation;
using Bazaar.Constellation.Vulkan;
using Cdax.Constellation.Renderer;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Client.Windows.Constellation;

/// <summary>
/// Composes the Windows head's GPU path for the Constellation pane (doc 19, owner 2026-10-30: Vulkan on every client): the Vulkan
/// backend from <see cref="BazaarConstellationVulkanServiceCollectionExtensions.AddBazaarConstellationVulkan"/> plus the Win32 child
/// window it draws into. The pane runs the capability check and shows a clear error when no device or window is usable (owner,
/// 2026-12-06: no fallback of any kind).
/// </summary>
public static class WindowsConstellationGpu
{
    /// <summary>Builds the options the head passes to <c>PaneModuleContext.With</c>.</summary>
    public static ConstellationGpuOptions Create()
    {
        var services = new ServiceCollection().AddBazaarConstellationVulkan().BuildServiceProvider();
        // A renderer attaches to one window, so every view gets its own instance from the registered factory.
        return new ConstellationGpuOptions(
            services.GetRequiredService<Func<IConstellationRenderer>>(),
            () => new Win32ConstellationHost());
    }

    /// <summary>The renderer the container resolves, for composition tests.</summary>
    internal static IConstellationRenderer Resolve() => new ServiceCollection().AddBazaarConstellationVulkan().BuildServiceProvider().GetRequiredService<IConstellationRenderer>();
}

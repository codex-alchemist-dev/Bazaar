using Bazaar.Client.Constellation;
using Bazaar.Constellation.Vulkan;
using Cdax.Constellation.Renderer;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Client.Linux.Constellation;

/// <summary>
/// Composes the Linux head's GPU path for the Constellation pane (doc 19, owner 2026-10-30: Vulkan on every client): the Vulkan
/// backend from <see cref="BazaarConstellationVulkanServiceCollectionExtensions.AddBazaarConstellationVulkan"/> plus the X11 child
/// window it draws into. The pane runs the capability check itself and records why when no device or window is usable.
/// </summary>
public static class LinuxConstellationGpu
{
    /// <summary>Builds the options the head passes to <c>PaneModuleContext.With</c>.</summary>
    public static ConstellationGpuOptions Create()
    {
        var services = new ServiceCollection().AddBazaarConstellationVulkan().BuildServiceProvider();
        // A renderer attaches to one window, so every view gets its own instance from the registered factory.
        return new ConstellationGpuOptions(
            services.GetRequiredService<Func<IConstellationRenderer>>(),
            () => new X11ConstellationHost());
    }
}

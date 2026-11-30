using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Constellation.Vulkan;

public static class BazaarConstellationVulkanServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Vulkan Constellation backend, and a factory for a fresh renderer per view (a renderer attaches to one
    /// window only). Only host composition calls this.
    /// TODO(component): move to the Bazaar component registration once the component model merges.
    /// </summary>
    public static IServiceCollection AddBazaarConstellationVulkan(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IConstellationRenderer, VulkanConstellationRenderer>();
        services.AddSingleton<Func<IConstellationRenderer>>(_ => () => new VulkanConstellationRenderer());
        return services;
    }
}

using Bazaar.Client.Constellation;
using Bazaar.Client.Windows.Constellation;
using Bazaar.Constellation.Vulkan;
using Cdax.Constellation.Renderer;

namespace Bazaar.Client.Windows.Tests;

public sealed class WindowsConstellationGpuTests
{
    [Fact]
    public void The_container_resolves_the_vulkan_backend_behind_the_renderer_interface()
    {
        using var renderer = WindowsConstellationGpu.Resolve();

        Assert.IsType<VulkanConstellationRenderer>(renderer);
    }

    [Fact]
    public void Each_view_gets_its_own_renderer()
    {
        var options = WindowsConstellationGpu.Create(_ => null);
        using var first = options.CreateRenderer();
        using var second = options.CreateRenderer();

        Assert.IsType<VulkanConstellationRenderer>(first);
        Assert.NotSame(first, second);
        Assert.False(options.UserPrefersSkia);
    }

    [Fact]
    public void The_skia_variable_forces_the_fallback()
    {
        var options = WindowsConstellationGpu.Create(name => name == WindowsConstellationGpu.SkiaVariable ? "1" : null);

        Assert.True(options.UserPrefersSkia);
    }
}

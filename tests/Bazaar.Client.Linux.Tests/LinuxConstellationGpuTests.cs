using Avalonia.Headless.XUnit;
using Bazaar.Client.Linux.Constellation;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Linux.Tests;

public class LinuxConstellationGpuTests
{
    [Fact]
    public void The_options_offer_a_renderer_and_an_x11_host()
    {
        var options = LinuxConstellationGpu.Create();

        using var first = options.CreateRenderer();
        using var second = options.CreateRenderer();
        Assert.NotSame(first, second);
        Assert.IsType<X11ConstellationHost>(options.CreateHost());
    }

    [AvaloniaFact]
    public void The_host_draws_into_an_xlib_window_that_does_not_exist_until_it_is_hosted()
    {
        var host = new X11ConstellationHost();

        Assert.Equal(RenderSurfaceKind.Xlib, host.Kind);
        Assert.Equal(0, host.Window);
    }
}

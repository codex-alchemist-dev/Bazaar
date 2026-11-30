using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Bazaar.Client.Constellation;
using Bazaar.Constellation.Rendering;
using Bazaar.Contracts.Panes;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation.Tests;

public class ConstellationGpuAttachTests
{
    private const string _graph = """{"nodes":[{"id":"a","label":"A","kind":"note"},{"id":"b","label":"B","kind":"note"}],"edges":[{"from":"a","to":"b"}]}""";

    [AvaloniaFact]
    public void A_usable_device_and_window_move_drawing_to_the_gpu_backend()
    {
        var renderer = new GpuRenderer(attach: true, devices: ["Test GPU"]);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host));

        host.Raise();

        Assert.Equal(ConstellationBackend.Vulkan, view.ActiveBackend);
        Assert.Equal(RenderSurfaceKind.Win32, renderer.Surface!.Value.Kind);
        Assert.Equal(0x1234, renderer.Surface!.Value.PlatformWindow);
        Assert.True(renderer.SceneSet);
        window.Close();
        Assert.True(renderer.Disposed);
    }

    [AvaloniaFact]
    public void No_vulkan_device_keeps_the_skia_path_and_says_why()
    {
        var renderer = new GpuRenderer(attach: true, devices: []);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host));

        host.Raise();

        Assert.Equal(ConstellationBackend.Skia, view.ActiveBackend);
        Assert.Contains("No Vulkan device", view.BackendReason, StringComparison.Ordinal);
        Assert.Null(renderer.Surface);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_attach_falls_back_to_skia()
    {
        var renderer = new GpuRenderer(attach: false, devices: ["Test GPU"]);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host));

        host.Raise();

        Assert.Equal(ConstellationBackend.Skia, view.ActiveBackend);
        Assert.Contains("could not attach", view.BackendReason, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void The_user_can_force_skia()
    {
        var renderer = new GpuRenderer(attach: true, devices: ["Test GPU"]);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host, UserPrefersSkia: true));

        host.Raise();

        Assert.Equal(ConstellationBackend.Skia, view.ActiveBackend);
        Assert.Null(renderer.Surface);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_gpu_options_the_pane_stays_on_skia()
    {
        var (view, window) = Show(null);

        Assert.Equal(ConstellationBackend.Skia, view.ActiveBackend);
        window.Close();
    }

    private static (ConstellationPaneView View, Window Window) Show(ConstellationGpuOptions? gpu)
    {
        var pane = new ConstellationPaneViewModel(ConstellationTestPanes.Descriptor(PaneKinds.Constellation, _graph));
        var view = new ConstellationPaneView(pane, gpu);
        var window = new Window { Content = view, Width = 800, Height = 600 };
        window.Show();
        return (view, window);
    }

    private sealed class FakeHost : NativeControlHost, IConstellationNativeSurface
    {
        public RenderSurfaceKind Kind => RenderSurfaceKind.Win32;

        public nint Display => 0x5678;

        public nint Window { get; private set; }

        public event EventHandler? WindowCreated;

        public void Raise()
        {
            Window = 0x1234;
            WindowCreated?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class GpuRenderer(bool attach, string[] devices) : IConstellationRenderer
    {
        public RenderSurface? Surface { get; private set; }
        public bool SceneSet { get; private set; }
        public bool Disposed { get; private set; }

        public RendererCapabilities Capabilities => new("vulkan", "1.3", devices, []);

        public RenderAttachResult Attach(RenderSurface surface)
        {
            if (attach)
            {
                Surface = surface;
            }

            return new RenderAttachResult(attach, attach ? string.Empty : "device lost");
        }

        public void SetScene(RenderScene scene) => SceneSet = true;

        public void SetNodeStyles(NodeStyleTable styles)
        {
        }

        public bool SubmitFrame(RenderFrame frame, double nowSeconds) => true;

        public void Resize(int widthPixels, int heightPixels)
        {
        }

        public void Draw(double nowSeconds)
        {
        }

        public void Dispose() => Disposed = true;
    }
}

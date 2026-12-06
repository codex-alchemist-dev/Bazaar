using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Bazaar.Client.Constellation.Abstractions;
using Bazaar.Contracts.Graph;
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
    public void No_vulkan_device_shows_a_clear_error_and_nothing_draws()
    {
        var renderer = new GpuRenderer(attach: true, devices: []);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host));

        host.Raise();

        Assert.Equal(ConstellationBackend.None, view.ActiveBackend);
        Assert.Contains("No Vulkan device", view.BackendReason, StringComparison.Ordinal);
        Assert.Null(renderer.Surface);
        Assert.Contains("cannot draw", ErrorText(view), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_refused_attach_shows_the_reason_as_an_error()
    {
        var renderer = new GpuRenderer(attach: false, devices: ["Test GPU"]);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host));

        host.Raise();

        Assert.Equal(ConstellationBackend.None, view.ActiveBackend);
        Assert.Contains("could not attach", view.BackendReason, StringComparison.Ordinal);
        Assert.Contains("device lost", ErrorText(view), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Without_gpu_options_the_pane_shows_an_error()
    {
        var (view, window) = Show(null);

        Assert.Equal(ConstellationBackend.None, view.ActiveBackend);
        Assert.Contains("cannot draw", ErrorText(view), StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void A_working_device_hides_the_error()
    {
        var renderer = new GpuRenderer(attach: true, devices: ["Test GPU"]);
        var host = new FakeHost();
        var (view, window) = Show(new ConstellationGpuOptions(() => renderer, () => host));

        host.Raise();

        Assert.Null(ErrorText(view));
        window.Close();
    }

    private sealed class FixedTiles(TileFrame frame) : IConstellationTileSource
    {
        public Task<TileFrame?> GetFrameAsync(ViewportRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<TileFrame?>(frame with { ViewId = request.ViewId, GraphVersion = request.GraphVersion });
    }

    [AvaloniaFact]
    public async Task The_gpu_backend_still_requests_tiles_and_is_fed_a_frame_in_scene_order()
    {
        const string model = """{"graphVersion":3,"nodeCount":2,"nodes":[{"id":"a","label":"A","kind":"note"},{"id":"b","label":"B","kind":"note"}],"edges":[{"from":"a","to":"b"}]}""";
        // The tile lists the nodes in the reverse of the model order; the frame must follow the model (scene) order.
        var tile = new TileFrame("constellation", 3, 1, new Bazaar.Contracts.Graph.TileKey(0, 0, 0), Bazaar.Contracts.Graph.ZoomTier.Near, 3, ["b", "a"],
            new float[] { 0.9f, 0.8f, 0, 0.1f, 0.2f, 0 }, []);
        var renderer = new GpuRenderer(attach: true, devices: ["Test GPU"]);
        var host = new FakeHost();
        var pane = new ConstellationPaneViewModel(ConstellationTestPanes.Descriptor(PaneKinds.Constellation, model), new FixedTiles(tile), 5000);
        var view = new ConstellationPaneView(pane, new ConstellationGpuOptions(() => renderer, () => host));
        var window = new Window { Content = view, Width = 800, Height = 600 };
        window.Show();
        host.Raise();

        for (int i = 0; i < 100 && renderer.Frames.Count == 0; i++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(ConstellationBackend.Vulkan, view.ActiveBackend);
        Assert.NotEmpty(renderer.Frames);
        Assert.All(renderer.Frames, f => Assert.Equal(2, f.NodeCount));
        window.Close();
    }

    private static string? ErrorText(ConstellationPaneView view) => view.GetVisualDescendants()
        .OfType<TextBlock>()
        .FirstOrDefault(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Constellation error" && t.IsVisible)?.Text;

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

        public List<RenderFrame> Frames { get; } = [];

        public bool SubmitFrame(RenderFrame frame, double nowSeconds)
        {
            Frames.Add(frame);
            return true;
        }

        public void Resize(int widthPixels, int heightPixels)
        {
        }

        public void Draw(double nowSeconds)
        {
        }

        public void Dispose() => Disposed = true;
    }
}

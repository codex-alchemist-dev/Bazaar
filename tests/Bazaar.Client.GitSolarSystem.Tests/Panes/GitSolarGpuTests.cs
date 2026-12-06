using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Bazaar.Client.Constellation;
using Bazaar.Client.GitSolarSystem.Abstractions;
using Bazaar.Client.GitSolarSystem.Panes;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.GitSolarSystem.Tests.Panes;

public class GitSolarGpuTests
{
    [AvaloniaFact]
    public void Without_a_vulkan_host_the_pane_shows_a_clear_error_and_draws_nothing()
    {
        using var pane = new GitSolarPaneViewModel(GitSolarFixtures.Descriptor(), new FakeGitSolarSource());
        var view = new GitSolarPaneView(pane);
        var window = new Window { Content = view, Width = 800, Height = 700 };
        window.Show();

        var gpu = view.GetVisualDescendants().OfType<GitSolarGpu>().Single();
        Assert.Equal(ConstellationBackend.None, gpu.ActiveBackend);
        Assert.Contains(gpu.GetVisualDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text!.Contains("cannot draw", StringComparison.Ordinal));
        window.Close();
    }

    [AvaloniaFact]
    public void A_usable_device_and_window_move_drawing_to_vulkan_and_the_scene_is_pushed()
    {
        var renderer = new FakeRenderer(["Test GPU"]);
        var host = new FakeHost();
        using var pane = new GitSolarPaneViewModel(GitSolarFixtures.Descriptor(), new FakeGitSolarSource());
        var view = new GitSolarPaneView(pane, new ConstellationGpuOptions(() => renderer, () => host));
        var window = new Window { Content = view, Width = 800, Height = 700 };
        window.Show();

        host.Raise();

        var gpu = view.GetVisualDescendants().OfType<GitSolarGpu>().Single();
        Assert.Equal(ConstellationBackend.Vulkan, gpu.ActiveBackend);
        Assert.True(renderer.Attached);
        window.Close();
        Assert.True(renderer.Disposed);
    }

    [AvaloniaFact]
    public void Once_attached_the_renderer_is_ticked_so_the_surface_is_drawn()
    {
        var renderer = new FakeRenderer(["Test GPU"]);
        var host = new FakeHost();
        using var pane = new GitSolarPaneViewModel(GitSolarFixtures.Descriptor(), new FakeGitSolarSource());
        var view = new GitSolarPaneView(pane, new ConstellationGpuOptions(() => renderer, () => host));
        var window = new Window { Content = view, Width = 800, Height = 700 };
        window.Show();

        host.Raise();
        for (int i = 0; i < 50 && renderer.Draws == 0; i++)
        {
            Thread.Sleep(20);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        Assert.True(renderer.Draws > 0, "The Vulkan surface was attached but never drawn.");
        window.Close();
    }

    [AvaloniaFact]
    public void No_device_is_an_error_not_a_fallback()
    {
        var renderer = new FakeRenderer([]);
        var host = new FakeHost();
        using var pane = new GitSolarPaneViewModel(GitSolarFixtures.Descriptor(), new FakeGitSolarSource());
        var view = new GitSolarPaneView(pane, new ConstellationGpuOptions(() => renderer, () => host));
        var window = new Window { Content = view, Width = 800, Height = 700 };
        window.Show();

        host.Raise();

        var gpu = view.GetVisualDescendants().OfType<GitSolarGpu>().Single();
        Assert.Equal(ConstellationBackend.None, gpu.ActiveBackend);
        Assert.Contains("No Vulkan device", gpu.BackendReason, StringComparison.Ordinal);
        Assert.False(renderer.Attached);
        window.Close();
    }

    private sealed class FakeHost : NativeControlHost, IConstellationNativeSurface
    {
        public RenderSurfaceKind Kind => RenderSurfaceKind.Xlib;

        public nint Display => 0x5678;

        public nint Window { get; private set; }

        public event EventHandler? WindowCreated;

        public void Raise()
        {
            Window = 0x1234;
            WindowCreated?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeRenderer(string[] devices) : IConstellationRenderer
    {
        public bool Attached { get; private set; }
        public bool Disposed { get; private set; }
        public int Draws { get; private set; }

        public RendererCapabilities Capabilities => new("vulkan", "1.3", devices, []);

        public RenderAttachResult Attach(RenderSurface surface)
        {
            Attached = true;
            return new RenderAttachResult(true, string.Empty);
        }

        public void SetScene(RenderScene scene)
        {
        }

        public void SetNodeStyles(NodeStyleTable styles)
        {
        }

        public bool SubmitFrame(RenderFrame frame, double nowSeconds) => true;

        public void Resize(int widthPixels, int heightPixels)
        {
        }

        public void Draw(double nowSeconds) => Draws++;

        public void Dispose() => Disposed = true;
    }
}

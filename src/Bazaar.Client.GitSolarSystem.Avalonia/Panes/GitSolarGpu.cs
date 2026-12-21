using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Constellation;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.GitSolarSystem.Panes;

/// <summary>
/// The Vulkan drawing of the Git Solar System (doc 19, doc 36; owner 2026-12-06: Vulkan only, no Skia). It hosts the head's native
/// child window next to the input layer, attaches the renderer once the window exists, and feeds it the scene and frames. Branch
/// colours come from the scene's cluster ids. With no device, no window or a refused attach it shows a plain error with the reason;
/// the commit list stays the keyboard and screen-reader view. Not verified on a real GPU yet.
/// </summary>
public sealed class GitSolarGpu : Grid
{
    private readonly ConstellationGpuOptions? _options;
    private readonly TextBlock _error;
    private NativeControlHost? _host;
    private DispatcherTimer? _timer;
    private ConstellationRenderLoop? _loop;
    private GitSolarScene? _scene;
    private RenderFrame? _frame;
    private string? _selectedSha;
    private bool _stale;

    public GitSolarGpu(Control input, ConstellationGpuOptions? options)
    {
        ArgumentNullException.ThrowIfNull(input);
        _options = options;
        _error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsVisible = false,
        };
        ThemeBinding.BindBrush(_error, TextBlock.ForegroundProperty, "color.text.danger");
        ThemeBinding.BindLength(_error, "space.md", space => _error.Margin = new Thickness(space));
        AutomationProperties.SetName(_error, "Git Solar System error");
        Children.Add(input);
        Children.Add(_error);
    }

    /// <summary>The drawing path in use: None until the Vulkan backend attaches.</summary>
    public ConstellationBackend ActiveBackend { get; private set; } = ConstellationBackend.None;

    /// <summary>Why <see cref="ActiveBackend"/> is what it is.</summary>
    public string BackendReason { get; private set; } = "This head did not offer a Vulkan backend, so the solar system cannot be drawn.";

    /// <summary>Pushes the scene and frame to the renderer when it is attached; otherwise keeps them for the attach.</summary>
    public void Load(GitSolarScene? scene, RenderFrame? frame)
    {
        bool newScene = !ReferenceEquals(scene, _scene);
        _scene = scene;
        _frame = frame;
        if (newScene)
        {
            ApplyOverlay();
        }

        if (_loop is null)
        {
            return;
        }

        if (newScene && scene is not null)
        {
            _loop.SetScene(scene.Scene);
        }

        if (frame is not null)
        {
            _loop.Submit(frame);
        }
    }

    /// <summary>
    /// Sets the selected commit and the stale tint, which the overlay draws (rings and edges follow the scene). The overlay is
    /// rebuilt at once, and the next frame shows it.
    /// </summary>
    public void SetSelection(string? selectedSha, bool stale)
    {
        _selectedSha = selectedSha;
        _stale = stale;
        ApplyOverlay();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        StartGpu();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer?.Stop();
        _loop?.Dispose();
        _loop = null;
        if (_host is not null)
        {
            Children.Remove(_host);
            _host = null;
        }

        ActiveBackend = ConstellationBackend.None;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var result = base.ArrangeOverride(arrangeSize);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        _loop?.Resize((int)(arrangeSize.Width * scale), (int)(arrangeSize.Height * scale));
        return result;
    }

    private void StartGpu()
    {
        if (_options is null)
        {
            ShowError(BackendReason);
            return;
        }

        if (_host is not null)
        {
            return;
        }

        var host = _options.CreateHost();
        if (host is not IConstellationNativeSurface surface)
        {
            ShowError("The head's native host does not expose a window handle, so the solar system cannot be drawn.");
            return;
        }

        _host = host;
        surface.WindowCreated += (_, _) => TryAttach(surface);
        Children.Insert(0, host);
    }

    private void TryAttach(IConstellationNativeSurface surface)
    {
        if (_loop is not null)
        {
            return;
        }

        var renderer = _options!.CreateRenderer();
        var choice = ConstellationBackendSelection.Choose(renderer.Capabilities.Devices.Count > 0, surface.Window != 0);
        if (choice.Backend != ConstellationBackend.Vulkan)
        {
            renderer.Dispose();
            Drop(choice.Reason);
            return;
        }

        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int width = Math.Max(1, (int)(Bounds.Width * scale));
        int height = Math.Max(1, (int)(Bounds.Height * scale));
        var loop = new ConstellationRenderLoop(renderer, ownsRenderer: true);
        var attach = loop.Attach(new RenderSurface(surface.Kind, surface.Display, surface.Window, width, height));
        if (!attach.Attached)
        {
            loop.Dispose();
            Drop($"Vulkan could not attach: {attach.Reason}");
            return;
        }

        _loop = loop;
        _timer ??= new DispatcherTimer(GitSolarCanvas.FrameInterval, DispatcherPriority.Render, (_, _) => _loop?.Tick());
        _timer.Start();
        ActiveBackend = ConstellationBackend.Vulkan;
        BackendReason = choice.Reason;
        _error.IsVisible = false;
        if (_scene is not null)
        {
            loop.SetScene(_scene.Scene);
        }

        if (_frame is not null)
        {
            loop.Submit(_frame);
        }

        ApplyOverlay();

        // The native window can be created after the last arrange, so the swapchain would stay at its first (empty) size: size it from the current bounds once layout has run.
        Dispatcher.UIThread.Post(ResizeToBounds, DispatcherPriority.Loaded);
    }

    private void ResizeToBounds()
    {
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (_loop is not null && Bounds.Width > 0 && Bounds.Height > 0)
        {
            _loop.Resize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        }
    }

    /// <summary>Hands the loop a planner for the scene, selection and stale state; removes the overlay when there is no scene.</summary>
    private void ApplyOverlay()
    {
        if (_loop is null)
        {
            return;
        }

        OverlayBuilder? builder = null;
        if (_scene is not null)
        {
            builder = new GitSolarOverlayPlanner(_scene, _selectedSha, _stale).Plan;
        }

        _ = _loop.SetOverlay(builder);
    }

    private void Drop(string reason)
    {
        ShowError(reason);
        if (_host is not null)
        {
            Children.Remove(_host);
            _host = null;
        }
    }

    private void ShowError(string reason)
    {
        ActiveBackend = ConstellationBackend.None;
        BackendReason = reason;
        _error.Text = "The Git Solar System cannot draw. " + reason;
        _error.IsVisible = true;
    }
}

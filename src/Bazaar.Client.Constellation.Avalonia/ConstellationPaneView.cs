using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation;

/// <summary>
/// Avalonia view of the Constellation 2D pane: the graph drawn by the Vulkan backend beside the accessible
/// node list. Pan by dragging, zoom with the wheel, focus by clicking a node or pressing a keymap key. In the shell the node list is the
/// keyboard list mirror (<see cref="ConstellationMirror"/>): the pane is an <see cref="ISelectableHost"/>, so with the panes region
/// active <c>j</c> and <c>k</c> move through the focused node's neighbours, Enter focuses one (a <c>FocusRequest</c>) and <c>+</c>
/// and <c>-</c> zoom (doc 100 section 3.3.1).
/// Positions are interpolated between server frames. When the head supplies <see cref="ConstellationGpuOptions"/> and a
/// Vulkan device can draw into the native child window, the Vulkan backend (<c>IConstellationRenderer</c>, doc 19) draws the
/// graph. There is no other drawing path (owner, 2026-12-06): when no Vulkan device or native window is usable the pane shows a plain
/// error saying why, and the accessible node list still works.
/// </summary>
public sealed class ConstellationPaneView : Grid, ISelectableHost
{
    /// <summary>How long the pane waits for the native window before it says it cannot draw.</summary>
    internal static readonly TimeSpan NativeWindowPatience = TimeSpan.FromSeconds(3); // not motion: a wait for the native window

    private const double _hitRadiusPixels = 8;
    private const double _dragThresholdPixels = 4;

    private readonly ConstellationPaneViewModel _pane;
    private readonly ConstellationMirror _mirror;
    private bool _syncingList;
    private readonly ListBox _list;
    private readonly Grid _side;
    private readonly TextBlock _heading;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConstellationCanvas _canvas;
    private readonly TextBlock _placeholder;
    private readonly TextBlock _gpuError;
    private Point? _pressAt;
    private Point _lastPointer;
    private bool _dragging;
    private readonly ConstellationGpuOptions? _gpu;
    private NativeControlHost? _gpuHost;
    private ConstellationRenderLoop? _gpuLoop;

    public ConstellationPaneView(ConstellationPaneViewModel pane)
        : this(pane, null)
    {
    }

    public ConstellationPaneView(ConstellationPaneViewModel pane, ConstellationGpuOptions? gpu)
    {
        _pane = pane ?? throw new ArgumentNullException(nameof(pane));
        _gpu = gpu;
        ColumnDefinitions = new ColumnDefinitions("*,190");
        // The sky is the renderer's (ConstellationSkyPalette); everything drawn around it takes theme tokens.
        Background = ConstellationSkyPalette.Background;
        MinHeight = 320;
        Focusable = true;

        _mirror = new ConstellationMirror(pane, Zoom);
        _canvas = new ConstellationCanvas(this);
        _placeholder = ThemeVisuals.Muted("No graph data yet. The view fills in once the server sends a graph snapshot.");
        var placeholderCard = Notice(_placeholder, 420, VerticalAlignment.Center);
        Grid.SetColumnSpan(placeholderCard, 2);
        _gpuError = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
        ThemeBinding.BindBrush(_gpuError, TextBlock.ForegroundProperty, "color.text.danger");
        AutomationProperties.SetName(_gpuError, "Constellation error");
        var gpuErrorCard = Notice(_gpuError, 460, VerticalAlignment.Top);
        _list = new ListBox
        {
            Background = Brushes.Transparent,
            ItemsSource = _mirror.Rows,
            // A long title wraps inside the column instead of being cut off at its edge.
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ConstellationMirrorRow>((row, _) => row is null ? new Panel() : (Control)NodeRowView(row, _pane.FocusedNodeId is not null)),
        };
        ThemeBinding.BindBrush(_list, ListBox.ForegroundProperty, "color.text.primary");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_list, "Graph nodes");
        _list.SelectionChanged += OnListSelectionChanged;
        _mirror.Changed += (_, _) => SyncList();
        _heading = ThemeVisuals.Label("Nodes");
        ThemeBinding.BindLength(_heading, "space.md", space => _heading.Margin = new Thickness(space, space, space, space / 2));
        // The side panel is the pane surface beside the sky, with a hairline between them, so the list reads as a panel and not as
        // stray text on the canvas.
        _side = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        ThemeBinding.BindBrush(_side, Panel.BackgroundProperty, "color.background.surface");
        Grid.SetRow(_list, 1);
        _side.Children.Add(_heading);
        _side.Children.Add(_list);
        var sideFrame = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = _side };
        ThemeBinding.BindBrush(sideFrame, Border.BorderBrushProperty, "color.border.default");
        sideFrame.Bind(IsVisibleProperty, _side.GetObservable(IsVisibleProperty));
        Grid.SetColumn(sideFrame, 1);
        _canvas.ClipToBounds = true;
        _canvas.SizeChanged += (_, _) =>
        {
            FitToTiles();
            RequestVisibleTiles();
        };
        Children.Add(_canvas);
        Children.Add(placeholderCard);
        Children.Add(gpuErrorCard);
        Children.Add(sideFrame);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick()); // not motion: the render frame tick
        _pane.PropertyChanged += (_, _) => Refresh();
        SizeChanged += (_, _) =>
        {
            FitToTiles();
            RequestVisibleTiles();
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            Resize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        };
        _placeholder.IsVisible = !_pane.HasData;
        _side.IsVisible = _pane.HasData;
        AttachedToVisualTree += (_, _) =>
        {
            // The pane draws and lists its own nodes and sizes itself to the space it is given, so a scroll viewer above it must not
            // measure it with unlimited height (it would sit at its minimum height in the corner of a tall card).
            for (var parent = this.GetVisualParent(); parent is not null; parent = parent.GetVisualParent())
            {
                if (parent is ScrollViewer viewer)
                {
                    viewer.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
                    break;
                }
            }
        };
    }

    public ConstellationPaneViewModel Pane => _pane;

    /// <summary>The keyboard list mirror the panes region drives (doc 100 section 3.3.1).</summary>
    public Bazaar.Client.Focus.ISelectable Selection => _mirror;

    /// <summary>The mirror itself, with its rows.</summary>
    public ConstellationMirror Mirror => _mirror;

    /// <summary>
    /// Zooms in or out by one step about the centre of the pane and steps the zoom tier (the <c>+</c> and <c>-</c> keys and the zoom
    /// commands). Returns false for any other command.
    /// </summary>
    public bool Zoom(ConstellationCommandKind kind)
    {
        if (kind is not (ConstellationCommandKind.ZoomIn or ConstellationCommandKind.ZoomOut))
        {
            return false;
        }

        _pane.Command(new ConstellationCommand(kind));
        double scale = RenderScale();
        int width = (int)(_canvas.Bounds.Width * scale);
        int height = (int)(_canvas.Bounds.Height * scale);
        if (width > 0 && height > 0)
        {
            _userMoved = true;
            _pane.Camera.ZoomAt(width / 2f, height / 2f, width, height, kind == ConstellationCommandKind.ZoomIn ? _keyZoomStep : 1f / _keyZoomStep);
            CameraMoved();
            RequestVisibleTiles();
        }

        return true;
    }

    /// <summary>Runs one of the pane's commands (back, forward, zoom; doc 100 section 3.3.1). Returns false for a command it does not own.</summary>
    public bool Run(ConstellationCommandKind kind) => kind switch
    {
        ConstellationCommandKind.ZoomIn or ConstellationCommandKind.ZoomOut => Zoom(kind),
        ConstellationCommandKind.Focus => ActivateSelection(),
        _ => RunNavigation(kind),
    };

    private bool RunNavigation(ConstellationCommandKind kind)
    {
        _pane.Command(new ConstellationCommand(kind));
        return true;
    }

    private bool ActivateSelection()
    {
        _mirror.Activate();
        return true;
    }

    // One zoom key step: a little more than a wheel notch (1.1), so a few presses cross a zoom tier.
    private const float _keyZoomStep = 1.25f;

    /// <summary>The drawing path in use. None until the Vulkan backend attaches to the native window.</summary>
    public ConstellationBackend ActiveBackend { get; private set; } = ConstellationBackend.None;

    /// <summary>Why <see cref="ActiveBackend"/> is what it is, for the pane's diagnostics.</summary>
    public string BackendReason { get; private set; } = "This window has no Vulkan backend. Open the Constellation in the desktop app on a machine with a Vulkan graphics driver.";

    /// <summary>True while the pane shows its no-data placeholder instead of a graph.</summary>
    public bool ShowsPlaceholder => _placeholder.IsVisible;

    /// <summary>The share of the window height the pane takes when its parent measures it with no height limit.</summary>
    private const double _unboundedHeightShare = 0.85;

    /// <summary>
    /// A pane stacked in a scroll viewer is measured with unlimited height. The node list would then grow to all its rows and the
    /// canvas, and so the Vulkan surface, to thousands of pixels, with the graph fitted far below the visible part. Measure against the
    /// window height instead, so the list scrolls inside the pane and the surface matches what is shown.
    /// </summary>
    protected override Size MeasureOverride(Size constraint)
    {
        if (double.IsInfinity(constraint.Height))
        {
            double window = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? 0;
            double bounded = Math.Max(MinHeight, window * _unboundedHeightShare);
            constraint = constraint.WithHeight(bounded);
        }

        return base.MeasureOverride(constraint);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
        StartGpu();
        ConstellationPaneCommands.Attach(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        StopGpu();
        ConstellationPaneCommands.Detach(this);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Creates the native child window and attaches the GPU backend once the window exists. Any refusal shows the error and
    /// records the reason; nothing else draws.
    /// </summary>
    private void StartGpu()
    {
        if (_gpu is null)
        {
            ShowGpuError(BackendReason);
            return;
        }

        if (_gpuHost is not null)
        {
            return;
        }

        var host = _gpu.CreateHost();
        if (host is not IConstellationNativeSurface surface)
        {
            BackendReason = "The window gave the graph no native surface. Restart the app; if this stays, save a support bundle and report it.";
            ShowGpuError(BackendReason);
            return;
        }

        _gpuHost = host;
        surface.WindowCreated += (_, _) => TryAttachGpu(surface);
        Children.Add(host);
        // A head with no display (a headless session) never creates the native window, so nothing would ever say why the sky is empty.
        DispatcherTimer.RunOnce(() =>
        {
            if (_gpuLoop is null && !_gpuError.IsVisible && ActiveBackend != ConstellationBackend.Vulkan && _gpuHost is not null)
            {
                ShowGpuError("No native window was created for the Vulkan surface. Run the app in a desktop session with a display.");
            }
        }, NativeWindowPatience);
    }

    private void TryAttachGpu(IConstellationNativeSurface surface)
    {
        if (_gpuLoop is not null || _gpu is null)
        {
            return;
        }

        var renderer = _gpu.CreateRenderer();
        bool deviceAvailable = renderer.Capabilities.Devices.Count > 0;
        var choice = ConstellationBackendSelection.Choose(deviceAvailable, surface.Window != 0);
        if (choice.Backend != ConstellationBackend.Vulkan)
        {
            renderer.Dispose();
            DropGpu(choice.Reason);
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
            DropGpu($"Vulkan could not attach: {attach.Reason}. Update the graphics driver, then reopen the Constellation.");
            return;
        }

        _gpuLoop = loop;
        loop.SetScene(_pane.Scene);
        loop.SetCamera(_pane.Camera);
        if (_pane.Scene is { } scene)
        {
            // Link lines for the scene's edges, drawn by the Vulkan overlay pass under the nodes.
            _ = loop.SetOverlay(new ConstellationEdgeOverlay(scene).Plan);
        }

        _gpuLoop = loop;
        FitToTiles();
        SubmitTilesToGpu();
        ActiveBackend = ConstellationBackend.Vulkan;
        BackendReason = choice.Reason;
        // Hidden by opacity, not IsVisible: a collapsed control has no size, and the fit and the tile requests read the canvas bounds.
        _canvas.Opacity = 0;
        _gpuError.IsVisible = false;
        Resize(width, height);
    }

    /// <summary>Shows the reason the graph cannot be drawn. No other path draws it.</summary>
    private void ShowGpuError(string reason)
    {
        ActiveBackend = ConstellationBackend.None;
        BackendReason = reason;
        // What happened, then what to do (doc 101 section 1.1); the node list beside it still works from the keyboard.
        _gpuError.Text = "The Constellation cannot draw the graph. " + reason;
        AutomationProperties.SetHelpText(_gpuError, _gpuError.Text);
        _gpuError.IsVisible = true;
    }

    private void DropGpu(string reason)
    {
        ShowGpuError(reason);
        if (_gpuHost is not null)
        {
            Children.Remove(_gpuHost);
            _gpuHost = null;
        }
    }

    private void StopGpu()
    {
        _gpuLoop?.Dispose();
        _gpuLoop = null;
        if (_gpuHost is not null)
        {
            Children.Remove(_gpuHost);
            _gpuHost = null;
        }

        ActiveBackend = ConstellationBackend.None;
    }

    private void Resize(int widthPixels, int heightPixels) => _gpuLoop?.Resize(widthPixels, heightPixels);

    /// <summary>Pushes a server frame into the pane and schedules a redraw.</summary>
    public bool ApplyFrame(RenderFrame frame)
    {
        bool applied = _pane.ApplyFrame(frame, Now());
        if (applied)
        {
            _canvas.InvalidateVisual();
            _gpuLoop?.Submit(ScaleForGpu(frame));
        }

        return applied;
    }

    private double Now() => _clock.Elapsed.TotalSeconds;

    private void Tick()
    {
        _gpuLoop?.Tick();
        if (_pane.IsAnimating(Now()))
        {
            _canvas.InvalidateVisual();
        }
    }

    private bool _userMoved;

    // Layout positions are in the server's own small units (a four-node graph spans about half a unit), but the camera zooms to at most
    // 64 pixels per unit. The view draws tile nodes at this many camera units per layout unit, set when the camera frames them, so
    // the graph fills the pane at any size. The request box is divided by it, so the server still sees layout units.
    private long _fittedVersion = -1;
    private int _fittedCount = -1;

    // Frames the graph once per graph, node count and surface size, until the person pans or zooms. The camera works in layout units
    // scaled by _gpuScale: the graph is framed at zoom 1, its extent filling the pane, so small layouts stay readable at any size.
    private void FitToTiles()
    {
        var nodes = _pane.TileNodes;
        double scale = RenderScale();
        double width = Bounds.Width * scale;
        double height = Bounds.Height * scale;
        if (_userMoved || nodes.Count == 0 || width < 1 || height < 1) return;
        long version = _pane.GraphVersion ?? -1;
        if (version == _fittedVersion && nodes.Count == _fittedCount && Math.Abs(width - _fittedWidth) < 1 && Math.Abs(height - _fittedHeight) < 1) return;

        _fittedVersion = version;
        _fittedCount = nodes.Count;
        _fittedWidth = width;
        _fittedHeight = height;

        float minX = nodes.Min(n => n.X), maxX = nodes.Max(n => n.X);
        float minY = nodes.Min(n => n.Y), maxY = nodes.Max(n => n.Y);
        float centreX = (minX + maxX) / 2, centreY = (minY + maxY) / 2;
        double extent = Math.Max(Math.Max(maxX - centreX, centreX - minX), Math.Max(maxY - centreY, centreY - minY));
        _gpuScale = GpuViewMath.FitScale(extent, width, height);

        var camera = _pane.Camera;
        camera.CenterOn((float)(centreX * _gpuScale), (float)(centreY * _gpuScale));
        camera.ZoomAt((float)(width / 2), (float)(height / 2), (int)width, (int)height, 1f / camera.Zoom);
        SubmitTilesToGpu();
        RequestVisibleTiles();
    }

    // The GPU path draws the layout positions, scaled by _gpuScale, and hit-tests against them through the same camera.
    private double _gpuScale = 1;

    private double RenderScale() => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;

    private void CameraMoved()
    {
        _gpuLoop?.CameraChanged();
        _canvas.InvalidateVisual();
    }

    private const double _titleEmSize = 12;
    private const double _starRadiusPixels = 5;

    /// <summary>
    /// Draws star titles over the GPU surface. Titles are chosen nearest the centre (at most <see cref="ConstellationLabels.MaxTitlesPerFrame"/>),
    /// cut to <see cref="ConstellationLabels.MaxTitleWidthPixels"/> with an ellipsis, and placed by <see cref="ConstellationSpread.PlaceLabels"/>
    /// so a title does not sit on a link, a star or another title. Positions are the camera's projection, in device-independent pixels.
    /// </summary>
    private void DrawTitles(DrawingContext context, Size size)
    {
        if (_gpuLoop is null || _pane.TileNodes.Count == 0 || size.Width < 1 || size.Height < 1) return;

        double scale = RenderScale();
        int widthDevice = (int)(size.Width * scale);
        int heightDevice = (int)(size.Height * scale);
        var onScreen = new List<(string Id, double X, double Y)>();
        foreach (var node in _pane.TileNodes)
        {
            var (x, y) = _pane.Camera.WorldToScreen((float)(node.X * _gpuScale), (float)(node.Y * _gpuScale), widthDevice, heightDevice);
            double sx = x / scale;
            double sy = y / scale;
            if (sx < -20 || sy < -20 || sx > size.Width + 20 || sy > size.Height + 20) continue;
            onScreen.Add((node.Id, sx, sy));
        }

        var chosen = ConstellationLabels.NearestToCentre(onScreen, size.Width / 2, size.Height / 2, ConstellationLabels.MaxTitlesPerFrame);
        var titles = new Dictionary<string, FormattedText>(StringComparer.Ordinal);
        var stars = new List<(string Id, double X, double Y, double LabelWidth, double LabelHeight)>();
        var position = onScreen.ToDictionary(star => star.Id, star => (star.X, star.Y), StringComparer.Ordinal);
        foreach (string id in chosen)
        {
            string text = _pane.TryGetNode(id, out var node) && !string.IsNullOrEmpty(node.Label) ? node.Label : id;
            var title = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, _titleEmSize, ConstellationSkyPalette.Title)
            {
                MaxTextWidth = ConstellationLabels.MaxTitleWidthPixels,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            titles[id] = title;
            var (sx, sy) = position[id];
            stars.Add((id, sx, sy, title.Width, title.Height));
        }

        var links = new List<(string From, string To)>();
        var pairs = _pane.Scene.EdgePairs.Span;
        for (int index = 0; index + 1 < pairs.Length; index += 2)
        {
            if (pairs[index] < 0 || pairs[index + 1] < 0 || pairs[index] >= _pane.Nodes.Count || pairs[index + 1] >= _pane.Nodes.Count) continue;
            string from = _pane.Nodes[pairs[index]].Id;
            string to = _pane.Nodes[pairs[index + 1]].Id;
            if (titles.ContainsKey(from) && titles.ContainsKey(to)) links.Add((from, to));
        }

        var placed = ConstellationSpread.PlaceLabels(stars, links, _starRadiusPixels, size.Width, size.Height);
        foreach (var (id, box) in placed)
        {
            context.DrawText(titles[id], new Point(box.X, box.Y));
        }
    }

    private RenderFrame ScaleForGpu(RenderFrame frame)
    {
        var source = frame.Positions.Span;
        var scaled = new float[source.Length];
        for (int index = 0; index < source.Length; index++)
        {
            scaled[index] = (float)(source[index] * _gpuScale);
        }

        return new RenderFrame(frame.Epoch, frame.Sequence, frame.Dimensions, scaled);
    }

    private double _fittedWidth;
    private double _fittedHeight;

    private long _gpuSequence;

    // The Vulkan renderer draws from layout frames in scene index order; the tile feed is what the pane has, so each tile update becomes
    // one frame (the spread display positions when the pane has made them, else the layout's own). Without this the GPU path has a scene
    // but no positions and shows only the background.
    private void SubmitTilesToGpu()
    {
        if (_gpuLoop is null)
        {
            return;
        }

        int count = _pane.Scene.NodeCount;
        var nodes = _pane.TileNodes;
        if (count == 0 || nodes.Count == 0)
        {
            return;
        }

        var positions = new float[count * 2];
        foreach (var node in nodes)
        {
            int index = _pane.IndexOf(node.Id);
            if (index < 0)
            {
                continue;
            }

            positions[index * 2] = (float)(node.X * _gpuScale);
            positions[(index * 2) + 1] = (float)(node.Y * _gpuScale);
        }

        _gpuLoop.Submit(new RenderFrame(_pane.GraphVersion ?? 0, ++_gpuSequence, 2, positions));
    }

    private void Refresh()
    {
        FitToTiles();
        SubmitTilesToGpu();
        SyncList();
        _placeholder.IsVisible = !_pane.HasData;
        _side.IsVisible = _pane.HasData;
        _canvas.InvalidateVisual();
    }

    /// <summary>Asks the pane for the nodes in the box the camera currently shows. Only cancellation is swallowed.</summary>
    private async void RequestVisibleTiles()
    {
        if (_canvas.Bounds.Width < 1 || _canvas.Bounds.Height < 1)
        {
            return;
        }

        try
        {
            // The camera is in scaled layout units; the server asks in layout units, so the box is divided by the same scale.
            double scale = RenderScale();
            int width = (int)(_canvas.Bounds.Width * scale);
            int height = (int)(_canvas.Bounds.Height * scale);
            var (x0, y0) = _pane.Camera.ScreenToWorld(0, 0, width, height);
            var (x1, y1) = _pane.Camera.ScreenToWorld(width, height, width, height);
            var box = new ConstellationBox((float)(x0 / _gpuScale), (float)(y0 / _gpuScale), (float)(x1 / _gpuScale), (float)(y1 / _gpuScale));
            await _pane.SetViewportAsync(box);
        }
        catch (OperationCanceledException)
        {
        }
    }

    // The title in the primary text colour, the kind beneath it as a muted caption (doc 19, the node list). The focused node is
    // the person's own focus, so it takes the accent text and the semibold weight, plus a bar at its leading edge and a spoken
    // "focused", so colour is never the only signal (doc 101 section 1.1).
    private static Border NodeRowView(ConstellationMirrorRow row, bool hasCentre)
    {
        var title = new TextBlock { Text = row.Label, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var kind = new TextBlock { Text = row.Kind };
        ThemeBinding.BindLength(kind, "font.size.caption", size => kind.FontSize = size);
        ThemeBinding.BindBrush(kind, TextBlock.ForegroundProperty, "color.text.muted");
        var frame = new Border { BorderThickness = new Thickness(2, 0, 0, 0), Child = new StackPanel { Children = { title, kind } } };
        ThemeBinding.BindLength(frame, "space.sm", space => frame.Padding = new Thickness(space, 0, 0, 0));
        AutomationProperties.SetName(frame, row.AccessibleName);
        if (hasCentre && !row.IsCentre && !row.IsNeighbour)
        {
            // Past the neighbourhood the list goes on with the rest of the graph, one step quieter so the neighbours read first.
            ThemeBinding.BindBrush(title, TextBlock.ForegroundProperty, "color.text.secondary");
        }

        if (row.IsCentre)
        {
            title.FontWeight = FontWeight.SemiBold;
            ThemeBinding.BindBrush(title, TextBlock.ForegroundProperty, "color.text.accent");
            ThemeBinding.BindBrush(frame, Border.BorderBrushProperty, "color.accent.default");
        }

        return frame;
    }

    // A notice over the sky (no data, or why the graph cannot be drawn): a raised card with a hairline, shown while its text is.
    private static Border Notice(TextBlock text, double maxWidth, VerticalAlignment vertical)
    {
        var card = new Border
        {
            Child = text,
            MaxWidth = maxWidth,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = vertical,
        };
        ThemeBinding.BindBrush(card, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(card, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(card, "radius.md");
        ThemeBinding.BindLength(card, "space.lg", space =>
        {
            card.Padding = new Thickness(space);
            card.Margin = new Thickness(space);
        });
        card.Bind(IsVisibleProperty, text.GetObservable(IsVisibleProperty));
        return card;
    }

    // The list shows the mirror's rows and its selection. A keyboard step (j, k) only moves the selection; a pick in the list itself
    // (a click, or the list's own arrow keys while it has focus) focuses that node, as before.
    private void SyncList()
    {
        _syncingList = true;
        try
        {
            if (!ReferenceEquals(_list.ItemsSource, _mirror.Rows))
            {
                _list.ItemsSource = _mirror.Rows;
            }

            _list.SelectedIndex = _mirror.Selected;
            if (_mirror.SelectedRow is { } row)
            {
                _list.ScrollIntoView(row);
            }
        }
        finally
        {
            _syncingList = false;
        }
    }

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingList || _list.SelectedIndex < 0)
        {
            return;
        }

        _mirror.Select(_list.SelectedIndex);
        _mirror.Activate();
    }

    /// <summary>
    /// The pane-local key table (<see cref="ConstellationKeymap"/>), used while the pane itself has keyboard focus (after a click on the
    /// graph) for keys the root key layer left alone (doc 100 section 3.3.1). <c>f</c> focuses the mirror's selected node.
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.KeySymbol is { Length: 1 } symbol && ConstellationKeymap.TryResolve(symbol, out var kind))
        {
            e.Handled = Run(kind);
        }
    }

    /// <summary>The input layer over the graph: pan, zoom and click-to-focus. The graph itself is drawn by the Vulkan backend only; this control draws nothing.</summary>
    private sealed class ConstellationCanvas : Control
    {
        private readonly ConstellationPaneView _owner;

        public ConstellationCanvas(ConstellationPaneView owner) => _owner = owner;

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            _owner.DrawTitles(context, Bounds.Size);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetPosition(this);
            _owner._pressAt = point;
            _owner._lastPointer = point;
            _owner._dragging = false;
            e.Pointer.Capture(this);
            // A click on the graph gives the pane keyboard focus, so its own key table applies (doc 100 section 3.3.1).
            _owner.Focus();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_owner._pressAt is not { } press)
            {
                return;
            }

            var point = e.GetPosition(this);
            if (!_owner._dragging && Distance(press, point) >= _dragThresholdPixels)
            {
                _owner._dragging = true;
            }

            if (_owner._dragging)
            {
                _owner._userMoved = true;
                double scale = _owner.RenderScale();
                _owner._pane.Camera.PanPixels((float)((point.X - _owner._lastPointer.X) * scale), (float)((point.Y - _owner._lastPointer.Y) * scale));
                _owner._lastPointer = point;
                _owner.CameraMoved();
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            e.Pointer.Capture(null);
            bool click = _owner._pressAt is not null && !_owner._dragging;
            bool dragged = _owner._dragging;
            var release = e.GetPosition(this);
            _owner._pressAt = null;
            if (click)
            {
                FocusAt(release);
            }

            if (dragged)
            {
                _owner.RequestVisibleTiles();
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var point = e.GetPosition(this);
            _owner._userMoved = true;
            double scale = _owner.RenderScale();
            _owner._pane.Camera.ZoomAt((float)(point.X * scale), (float)(point.Y * scale), (int)(Bounds.Width * scale), (int)(Bounds.Height * scale),
                e.Delta.Y > 0 ? 1.1f : 1f / 1.1f);
            _owner.CameraMoved();
            InvalidateVisual();
            _owner.RequestVisibleTiles();
        }

        private void FocusAt(Point screenPoint)
        {
            var pane = _owner._pane;
            double scale = _owner.RenderScale();
            int width = (int)(Bounds.Width * scale);
            int height = (int)(Bounds.Height * scale);
            var (wx, wy) = pane.Camera.ScreenToWorld((float)(screenPoint.X * scale), (float)(screenPoint.Y * scale), width, height);
            var (lx, ly) = GpuViewMath.ToLayout(wx, wy, _owner._gpuScale);
            float radiusLayout = (float)(_hitRadiusPixels * scale / pane.Camera.Zoom / _owner._gpuScale);
            int hit = pane.Grid.NearestNode(lx, ly, radiusLayout);
            if (hit >= 0 && hit < pane.Nodes.Count)
            {
                pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, pane.Nodes[hit].Id));
            }
        }

        private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
    }
}

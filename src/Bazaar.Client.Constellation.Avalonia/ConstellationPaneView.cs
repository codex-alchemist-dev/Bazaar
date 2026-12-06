using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation;

/// <summary>
/// Avalonia view of the Constellation 2D pane: the graph drawn by the Vulkan backend beside the accessible
/// node list. Pan by dragging, zoom with the wheel, focus by clicking a node or pressing a keymap key.
/// Positions are interpolated between server frames. When the head supplies <see cref="ConstellationGpuOptions"/> and a
/// Vulkan device can draw into the native child window, the Vulkan backend (<c>IConstellationRenderer</c>, doc 19) draws the
/// graph. There is no other drawing path (owner, 2026-12-06): when no Vulkan device or native window is usable the pane shows a plain
/// error saying why, and the accessible node list still works.
/// </summary>
public sealed class ConstellationPaneView : Grid
{
    private const double _hitRadiusPixels = 8;
    private const double _dragThresholdPixels = 4;
    private const double _tileCoreRadiusPixels = 6;
    private const double _labelMaxWidthPixels = 150;
    // Night-sky look from the renderer's own theme (doc 19, doc 93 Void): true black ground, star colours spread over the
    private static readonly NightSkyTheme _theme = ConstellationNodeStyles.DefaultTheme;
    private static readonly IBrush _backgroundBrush = new SolidColorBrush(ToColor(_theme.Background.R, _theme.Background.G, _theme.Background.B));
    private static readonly IBrush _panelBrush = new SolidColorBrush(Color.FromRgb(15, 18, 28));
    private static Color ToColor(float r, float g, float b, byte alpha = 255) => Color.FromArgb(
        alpha,
        (byte)Math.Clamp((int)Math.Round(r * 255f), 0, 255),
        (byte)Math.Clamp((int)Math.Round(g * 255f), 0, 255),
        (byte)Math.Clamp((int)Math.Round(b * 255f), 0, 255));

    private readonly ConstellationPaneViewModel _pane;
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
        Background = _backgroundBrush;
        MinHeight = 320;
        Focusable = true;

        _canvas = new ConstellationCanvas(this);
        _placeholder = new TextBlock
        {
            Text = "No graph data yet. The view fills in once the server sends a graph snapshot.",
            Margin = new Thickness(16),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.7,
            Foreground = new SolidColorBrush(Color.FromRgb(200, 210, 230)),
        };
        Grid.SetColumnSpan(_placeholder, 2);
        _gpuError = new TextBlock
        {
            Margin = new Thickness(16),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxWidth = 460,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsVisible = false,
            Foreground = new SolidColorBrush(Color.FromRgb(255, 170, 150)),
        };
        AutomationProperties.SetName(_gpuError, "Constellation error");
        _list = new ListBox
        {
            Margin = new Thickness(8, 0, 0, 0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(200, 210, 230)),
            ItemsSource = AccessibleRows(),
            // A long title wraps inside the column instead of being cut off at its edge.
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<NodeRow>((row, _) => row is null ? new Panel() : new StackPanel
            {
                Children =
                {
                    // The title in the primary text colour, the kind beneath it in the secondary style (doc 19, the node list).
                    new TextBlock { Text = (row.Focused ? "▶ " : string.Empty) + row.Label, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(214, 224, 244)) },
                    new TextBlock { Text = row.Kind, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(125, 138, 165)) },
                },
            }),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        var itemStyle = new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x));
        itemStyle.Setters.Add(new Avalonia.Styling.Setter(ListBoxItem.ForegroundProperty, new SolidColorBrush(Color.FromRgb(200, 210, 230))));
        _list.Styles.Add(itemStyle);
        AutomationProperties.SetName(_list, "Graph nodes");
        _list.SelectionChanged += OnListSelectionChanged;
        _heading = new TextBlock
        {
            Text = "NODES",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(16, 10, 0, 6),
            Foreground = new SolidColorBrush(Color.FromRgb(125, 138, 165)),
        };
        // The side panel sits on a lifted surface beside the sky, so the list reads as a panel and not as stray text on the canvas.
        _side = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Background = _panelBrush };
        Grid.SetRow(_list, 1);
        _side.Children.Add(_heading);
        _side.Children.Add(_list);
        Grid.SetColumn(_side, 1);
        _canvas.ClipToBounds = true;
        _canvas.SizeChanged += (_, _) =>
        {
            FitToTiles();
            RequestVisibleTiles();
        };
        Children.Add(_canvas);
        Children.Add(_placeholder);
        Children.Add(_gpuError);
        Children.Add(_side);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Tick());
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

    /// <summary>The drawing path in use. None until the Vulkan backend attaches to the native window.</summary>
    public ConstellationBackend ActiveBackend { get; private set; } = ConstellationBackend.None;

    /// <summary>Why <see cref="ActiveBackend"/> is what it is, for the pane's diagnostics.</summary>
    public string BackendReason { get; private set; } = "This head did not offer a Vulkan backend, so the graph cannot be drawn.";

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
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        StopGpu();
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
            BackendReason = "The head's native host does not expose a window handle, so the graph cannot be drawn.";
            ShowGpuError(BackendReason);
            return;
        }

        _gpuHost = host;
        surface.WindowCreated += (_, _) => TryAttachGpu(surface);
        Children.Add(host);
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
            DropGpu($"Vulkan could not attach: {attach.Reason}");
            return;
        }

        _gpuLoop = loop;
        loop.SetScene(_pane.Scene);
        if (_pane.Scene is { } scene)
        {
            // Link lines for the scene's edges, drawn by the Vulkan overlay pass under the nodes.
            _ = loop.SetOverlay(new ConstellationEdgeOverlay(scene).Plan);
        }

        _gpuLoop = loop;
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
        _gpuError.Text = "The Constellation cannot draw the graph. " + reason;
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
            _gpuLoop?.Submit(frame);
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

    // Frames the tile nodes in the pane once per graph and node count, until the person pans or zooms: the layout's world units are
    // arbitrary, so without this the stars sit bunched in a corner at the default zoom.
    private void FitToTiles()
    {
        var nodes = _pane.TileNodes;
        // The canvas is one column of this grid (the node list is the other), so the layout is spread over the canvas, not the whole pane.
        double canvasWidth = _canvas.Bounds.Width;
        double canvasHeight = _canvas.Bounds.Height;
        if (_userMoved || nodes.Count == 0 || canvasWidth < 1 || canvasHeight < 1) return;
        long version = _pane.GraphVersion ?? -1;
        if (version == _fittedVersion && nodes.Count == _fittedCount && Math.Abs(canvasWidth - _fittedWidth) < 1 && Math.Abs(canvasHeight - _fittedHeight) < 1) return;

        _fittedVersion = version;
        _fittedCount = nodes.Count;
        _fittedWidth = canvasWidth;
        _fittedHeight = canvasHeight;

        // Room around the stars: the star and a margin on the left, the star, its title and a margin on the right, a margin above and below.
        double left = _tileCoreRadiusPixels + 18;
        double right = canvasWidth - (_tileCoreRadiusPixels + 8 + _labelMaxWidthPixels + 12);
        double top = 32;
        double bottom = canvasHeight - 32;
        if (right <= left) right = left + 1;
        if (bottom <= top) bottom = top + 1;
        _display = ConstellationSpread.Place(nodes.Select(n => (n.Id, n.X, n.Y)).ToList(), left, top, right, bottom, _minNodeSpacingPixels);

        // The display positions are canvas pixels, so the camera is the identity: zoom 1 centred on the canvas centre.
        _pane.Camera.CenterOn((float)(canvasWidth / 2), (float)(canvasHeight / 2));
        _pane.Camera.ZoomAt((float)(canvasWidth / 2), (float)(canvasHeight / 2), (int)canvasWidth, (int)canvasHeight, 1f / _pane.Camera.Zoom);
        RequestVisibleTiles();
    }

    // The layout's positions are in the server's own small units and bunch where the graph has hubs. The view spreads them over the
    // canvas (display only: the server layout is unchanged) with a minimum spacing between stars, so titles and links stay readable.
    private Dictionary<string, (float X, float Y)>? _display;
    private const double _minNodeSpacingPixels = 72;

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

            (float x, float y) = _display is not null && _display.TryGetValue(node.Id, out var shown) ? shown : (node.X, node.Y);
            positions[index * 2] = x;
            positions[(index * 2) + 1] = y;
        }

        _gpuLoop.Submit(new RenderFrame(_pane.GraphVersion ?? 0, ++_gpuSequence, 2, positions));
    }

    private void Refresh()
    {
        FitToTiles();
        SubmitTilesToGpu();
        _list.ItemsSource = AccessibleRows();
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
            // Once the stars are spread the camera shows display pixels, not layout units, so the request asks for the whole layout (the
            // server still caps the node count); before that the camera box and the layout share units.
            var box = _display is null ? _pane.VisibleBox((int)_canvas.Bounds.Width, (int)_canvas.Bounds.Height) : new ConstellationBox(-1e5f, -1e5f, 1e5f, 1e5f);
            await _pane.SetViewportAsync(box);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed record NodeRow(string NodeId, string Label, string Kind, bool Focused);

    private List<NodeRow> AccessibleRows() => _pane.AccessibleList.Items
        .Select(item => new NodeRow(item.NodeId, item.Label, item.Kind, item.IsFocused))
        .ToList();

    private void OnListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        int index = _list.SelectedIndex;
        if (index < 0 || index >= _pane.AccessibleList.Items.Count)
        {
            return;
        }

        _pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, _pane.AccessibleList.Items[index].NodeId));
    }

    /// <summary>The input layer over the graph: pan, zoom and click-to-focus. The graph itself is drawn by the Vulkan backend only; this control draws nothing.</summary>
    private sealed class ConstellationCanvas : Control
    {
        private readonly ConstellationPaneView _owner;

        public ConstellationCanvas(ConstellationPaneView owner) => _owner = owner;

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetPosition(this);
            _owner._pressAt = point;
            _owner._lastPointer = point;
            _owner._dragging = false;
            e.Pointer.Capture(this);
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
                _owner._pane.Camera.PanPixels((float)(point.X - _owner._lastPointer.X), (float)(point.Y - _owner._lastPointer.Y));
                _owner._lastPointer = point;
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
            _owner._pane.Camera.ZoomAt((float)point.X, (float)point.Y, (int)Bounds.Width, (int)Bounds.Height,
                e.Delta.Y > 0 ? 1.1f : 1f / 1.1f);
            InvalidateVisual();
            _owner.RequestVisibleTiles();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            string? symbol = e.KeySymbol;
            if (symbol is { Length: 1 } && ConstellationKeymap.TryResolve(symbol, out var kind))
            {
                _owner._pane.Command(new ConstellationCommand(kind));
                e.Handled = true;
            }
        }

        private void FocusAt(Point screenPoint)
        {
            var pane = _owner._pane;
            int width = (int)Bounds.Width;
            int height = (int)Bounds.Height;
            var (wx, wy) = pane.Camera.ScreenToWorld((float)screenPoint.X, (float)screenPoint.Y, width, height);
            float radiusWorld = (float)(_hitRadiusPixels / pane.Camera.Zoom);
            int hit = pane.Grid.NearestNode(wx, wy, radiusWorld);
            if (hit >= 0 && hit < pane.Nodes.Count)
            {
                pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, pane.Nodes[hit].Id));
            }
        }

        private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
    }
}

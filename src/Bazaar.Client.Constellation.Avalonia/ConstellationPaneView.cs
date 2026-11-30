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
/// Avalonia view of the Constellation 2D pane: the drawn graph (the Skia fallback path) beside the accessible
/// node list. Pan by dragging, zoom with the wheel, focus by clicking a node or pressing a keymap key.
/// Positions are interpolated between server frames. When the head supplies <see cref="ConstellationGpuOptions"/> and a
/// Vulkan device can draw into the native child window, the Vulkan backend (<c>IConstellationRenderer</c>, doc 19) draws the
/// graph; otherwise the Skia path stays (owner, 2026-11-01).
/// </summary>
public sealed class ConstellationPaneView : Grid
{
    private const double _hitRadiusPixels = 8;
    private const double _dragThresholdPixels = 4;
    // Night-sky look from the renderer's own theme (doc 19, doc 93 Void): true black ground, star colours spread over the
    // cluster ids by the golden ratio, a soft glow behind each core. The Skia fallback draws the same picture the GPU path does.
    private static readonly NightSkyTheme _theme = ConstellationNodeStyles.DefaultTheme;
    private static readonly IBrush _backgroundBrush = new SolidColorBrush(ToColor(_theme.Background.R, _theme.Background.G, _theme.Background.B));
    private static readonly IBrush _panelBrush = new SolidColorBrush(Color.FromRgb(15, 18, 28));
    private static readonly IBrush _edgeBrush = new SolidColorBrush(Color.FromArgb(120, 170, 195, 255));
    private static readonly IBrush _focusBrush = new SolidColorBrush(Color.FromRgb(255, 255, 255));
    private static readonly Pen _edgePen = new(_edgeBrush, 1);
    private static readonly IBrush _arrowBrush = new SolidColorBrush(Color.FromArgb(235, 190, 210, 255));
    private static readonly Pen _focusRingPen = new(new SolidColorBrush(Color.FromRgb(255, 214, 120)), 1.5);
    private const double _coreRadiusPixels = 5;
    private const double _tileCoreRadiusPixels = 6;
    private const double _labelMaxWidthPixels = 150;
    private static readonly Typeface _labelTypeface = new(FontFamily.Default);
    private static readonly Pen _hoverRingPen = new(new SolidColorBrush(Color.FromArgb(200, 190, 210, 255)), 1.2);
    private static readonly IBrush _labelPlateBrush = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0));
    private static readonly IBrush _labelBrush = new SolidColorBrush(Color.FromRgb(214, 224, 244));
    private const double _glowScale = 4.5;

    private static Color ToColor(float r, float g, float b, byte alpha = 255) => Color.FromArgb(
        alpha,
        (byte)Math.Clamp((int)Math.Round(r * 255f), 0, 255),
        (byte)Math.Clamp((int)Math.Round(g * 255f), 0, 255),
        (byte)Math.Clamp((int)Math.Round(b * 255f), 0, 255));

    /// <summary>
    /// Hue family of doc 93: hues stepped by the golden angle (about 137.5 degrees) so any number of clusters or kinds get
    /// distinct, very colourful stars, at fixed saturation and value (bright on the Void ground).
    /// </summary>
    private static Color StarColor(int clusterId, byte alpha = 255)
    {
        double hue = ((clusterId * 137.50776405) % 360 + 360) % 360;
        return FromHsv(hue, 0.62, 1.0, alpha);
    }

    private static Color FromHsv(double hue, double saturation, double value, byte alpha)
    {
        double c = value * saturation;
        double x = c * (1 - Math.Abs(((hue / 60) % 2) - 1));
        double m = value - c;
        (double r, double g, double b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return ToColor((float)(r + m), (float)(g + m), (float)(b + m), alpha);
    }

    /// <summary>Known node kinds keep one fixed hue slot each (doc 19 kinds), so a kind has the same colour in every pane.</summary>
    private static readonly string[] _kindSlots = ["gc", "task", "pr", "commit", "branch", "screenshot", "note", "decision", "doc"];

    private static int KindSlot(string kind)
    {
        int index = Array.IndexOf(_kindSlots, kind);
        return index >= 0 ? index : _kindSlots.Length + ConstellationCanvas.StableHash(kind);
    }

    /// <summary>A star: soft radial glow in the cluster colour, then the bright core.</summary>
    /// <summary>A link from <paramref name="from"/> to <paramref name="to"/>: the line, with a small arrowhead at the target end so the direction of the link shows.</summary>
    private static void DrawLink(DrawingContext context, Point from, Point to, double targetRadius)
    {
        context.DrawLine(_edgePen, from, to);
        double dx = to.X - from.X;
        double dy = to.Y - from.Y;
        double length = Math.Sqrt((dx * dx) + (dy * dy));
        if (length < targetRadius * 3)
        {
            return;
        }

        double ux = dx / length;
        double uy = dy / length;
        // The tip stops at the edge of the target star, so the head is not hidden under it.
        var tip = new Point(to.X - (ux * (targetRadius + 2)), to.Y - (uy * (targetRadius + 2)));
        const double size = 11;
        var left = new Point(tip.X - (ux * size) - (uy * size * 0.4), tip.Y - (uy * size) + (ux * size * 0.4));
        var right = new Point(tip.X - (ux * size) + (uy * size * 0.4), tip.Y - (uy * size) - (ux * size * 0.4));
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(tip, true);
            g.LineTo(left);
            g.LineTo(right);
            g.EndFigure(true);
        }

        context.DrawGeometry(_arrowBrush, null, head);
    }

    private static void DrawStar(DrawingContext context, Point at, Color color, double coreRadius)
    {
        double glowRadius = coreRadius * _glowScale;
        var glow = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = RelativeScalar.Parse("50%"),
            RadiusY = RelativeScalar.Parse("50%"),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(120, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1),
            },
        };
        using (context.PushTransform(Matrix.CreateTranslation(at.X - glowRadius, at.Y - glowRadius)))
        {
            context.DrawEllipse(glow, null, new Point(glowRadius, glowRadius), glowRadius, glowRadius);
        }

        context.DrawEllipse(new SolidColorBrush(color), null, at, coreRadius, coreRadius);
    }

    private readonly ConstellationPaneViewModel _pane;
    private readonly ListBox _list;
    private readonly Grid _side;
    private readonly TextBlock _heading;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConstellationCanvas _canvas;
    private readonly TextBlock _placeholder;
    private Point? _pressAt;
    private Point _lastPointer;
    private bool _dragging;
    private float[] _sampled = [];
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
        // Hovering a row rings its node in the graph; leaving the list clears it.
        _list.PointerMoved += (_, e) =>
        {
            string? id = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>()?.DataContext is NodeRow row ? row.NodeId : null;
            if (id != _hoverId)
            {
                _hoverId = id;
                _canvas.InvalidateVisual();
            }
        };
        _list.PointerExited += (_, _) =>
        {
            if (_hoverId is not null)
            {
                _hoverId = null;
                _canvas.InvalidateVisual();
            }
        };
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

    /// <summary>The drawing path in use. Skia until a GPU backend attaches to the native window.</summary>
    public ConstellationBackend ActiveBackend { get; private set; } = ConstellationBackend.Skia;

    /// <summary>Why <see cref="ActiveBackend"/> is what it is, for the pane's diagnostics.</summary>
    public string BackendReason { get; private set; } = "No GPU backend was offered, so the Skia path is used.";

    /// <summary>True while the pane shows its no-data placeholder instead of a graph.</summary>
    public bool ShowsPlaceholder => _placeholder.IsVisible;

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
    /// Creates the native child window and attaches the GPU backend once the window exists. Any refusal keeps the Skia canvas
    /// and records the reason.
    /// </summary>
    private void StartGpu()
    {
        if (_gpu is null || _gpuHost is not null)
        {
            return;
        }

        var host = _gpu.CreateHost();
        if (host is not IConstellationNativeSurface surface)
        {
            BackendReason = "The head's native host does not expose a window handle, so the Skia path is used.";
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
        var choice = ConstellationBackendSelection.Choose(deviceAvailable, surface.Window != 0, _gpu.UserPrefersSkia);
        if (choice.Backend != ConstellationBackend.Vulkan)
        {
            renderer.Dispose();
            FallBackToSkia(choice.Reason);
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
            FallBackToSkia($"Vulkan could not attach: {attach.Reason}");
            return;
        }

        _gpuLoop = loop;
        loop.SetScene(_pane.Scene);
        ActiveBackend = ConstellationBackend.Vulkan;
        BackendReason = choice.Reason;
        _canvas.IsVisible = false;
        Resize(width, height);
    }

    private void FallBackToSkia(string reason)
    {
        ActiveBackend = ConstellationBackend.Skia;
        BackendReason = reason;
        _canvas.IsVisible = true;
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

        ActiveBackend = ConstellationBackend.Skia;
        _canvas.IsVisible = true;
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
    private string? _hoverId;

    private double _fittedWidth;
    private double _fittedHeight;

    private void Refresh()
    {
        FitToTiles();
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

    /// <summary>Draws the graph. Kept private to the view; the model stays free of Avalonia types.</summary>
    private sealed class ConstellationCanvas : Control
    {
        private readonly ConstellationPaneView _owner;

        public ConstellationCanvas(ConstellationPaneView owner) => _owner = owner;

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            DrawSky(context, Bounds.Size);
            var pane = _owner._pane;
            int count = pane.Nodes.Count;
            int width = (int)Math.Max(1, Bounds.Width);
            int height = (int)Math.Max(1, Bounds.Height);

            // Tile nodes come from the viewport request and are drawn as they are; they skip the layout interpolator.
            if (pane.TileNodes.Count > 0)
            {
                DrawTiles(context, pane, width, height);
                return;
            }

            if (count == 0)
            {
                return;
            }

            if (_owner._sampled.Length != count * 2)
            {
                _owner._sampled = new float[count * 2];
            }

            // Sample from interpolator; without a frame, nodes sit at the origin and draw nothing useful.
            if (!pane.Interpolator.Sample(_owner.Now(), _owner._sampled))
            {
                return;
            }

            float[] xy = _owner._sampled;
            var screen = new Point[count];
            for (int i = 0; i < count; i++)
            {
                var (sx, sy) = pane.Camera.WorldToScreen(xy[i * 2], xy[(i * 2) + 1], width, height);
                screen[i] = new Point(sx, sy);
            }

            var edges = pane.Scene.EdgePairs.Span;
            for (int e = 0; e + 1 < edges.Length; e += 2)
            {
                DrawLink(context, screen[edges[e]], screen[edges[e + 1]], _coreRadiusPixels);
            }

            var clusters = pane.Scene.ClusterIds.Span;
            for (int i = 0; i < count; i++)
            {
                bool focused = pane.IsFocused(pane.Nodes[i].Id);
                int cluster = clusters.IsEmpty ? KindSlot(pane.Nodes[i].Kind) : clusters[i];
                DrawStar(context, screen[i], focused ? Colors.White : StarColor(cluster), focused ? _coreRadiusPixels * 1.6 : _coreRadiusPixels);
                if (focused)
                {
                    context.DrawEllipse(null, _focusRingPen, screen[i], _coreRadiusPixels * 3, _coreRadiusPixels * 3);
                }
            }
        }

        // The night-sky surface (doc 19, doc 93 Void): the theme's ground at the edges, lifted toward a deep blue at the centre, and a
        // fixed scatter of faint stars. Deterministic, so a frame never flickers.
        private static void DrawSky(DrawingContext context, Size size)
        {
            var sky = new RadialGradientBrush
            {
                Center = RelativePoint.Center,
                GradientOrigin = RelativePoint.Center,
                RadiusX = RelativeScalar.Parse("85%"),
                RadiusY = RelativeScalar.Parse("85%"),
            };
            sky.GradientStops.Add(new GradientStop(Color.FromRgb(19, 25, 46), 0));
            sky.GradientStops.Add(new GradientStop(Color.FromRgb(8, 10, 20), 0.65));
            sky.GradientStops.Add(new GradientStop(ToColor(_theme.Background.R, _theme.Background.G, _theme.Background.B), 1));
            context.FillRectangle(sky, new Rect(size));
            uint state = 2463534242;
            for (int i = 0; i < 70; i++)
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                double x = (state & 0xFFFF) / 65535d * size.Width;
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                double y = (state & 0xFFFF) / 65535d * size.Height;
                byte alpha = (byte)(28 + (i % 4 * 14));
                context.DrawEllipse(new SolidColorBrush(Color.FromArgb(alpha, 200, 214, 255)), null, new Point(x, y), i % 9 == 0 ? 1.3 : 0.8, i % 9 == 0 ? 1.3 : 0.8);
            }
        }

        private void DrawTiles(DrawingContext context, ConstellationPaneViewModel pane, int width, int height)
        {
            var display = _owner._display;
            var at = new Dictionary<string, Point>(pane.TileNodes.Count, StringComparer.Ordinal);
            foreach (var node in pane.TileNodes)
            {
                // Spread positions are canvas pixels (the camera is the identity until the person pans or zooms); a node the spread did
                // not place yet (a tile that arrived after the fit) falls back to its layout position.
                var world = display is not null && display.TryGetValue(node.Id, out var placed) ? placed : (node.X * 100f, node.Y * 100f);
                var (tx, ty) = pane.Camera.WorldToScreen(world.Item1, world.Item2, width, height);
                at[node.Id] = new Point(tx, ty);
            }

            // Edges first so the stars sit on top of them.
            var pairs = pane.Scene.EdgePairs.Span;
            var links = new List<(string From, string To)>();
            for (int e = 0; e + 1 < pairs.Length; e += 2)
            {
                string fromId = pane.Nodes[pairs[e]].Id;
                string toId = pane.Nodes[pairs[e + 1]].Id;
                if (at.TryGetValue(fromId, out var from) && at.TryGetValue(toId, out var to))
                {
                    DrawLink(context, from, to, _tileCoreRadiusPixels);
                    links.Add((fromId, toId));
                }
            }

            bool labelled = pane.TileNodes.Count <= 80;
            Dictionary<string, FormattedText> texts = [];
            if (labelled)
            {
                foreach (var node in pane.TileNodes)
                {
                    if (!pane.TryGetNode(node.Id, out var model)) continue;
                    texts[node.Id] = new FormattedText(model.Label, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, _labelTypeface, 12, _labelBrush)
                    {
                        MaxTextWidth = _labelMaxWidthPixels,
                        MaxTextHeight = 16,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                }
            }

            var boxes = labelled
                ? ConstellationSpread.PlaceLabels(
                    [.. pane.TileNodes.Where(n => texts.ContainsKey(n.Id)).Select(n => (n.Id, at[n.Id].X, at[n.Id].Y, Math.Min(texts[n.Id].Width, _labelMaxWidthPixels), Math.Min(texts[n.Id].Height, 16d)))],
                    links, _tileCoreRadiusPixels, width, height)
                : [];

            foreach (var node in pane.TileNodes)
            {
                var point = at[node.Id];
                bool known = pane.TryGetNode(node.Id, out var model);
                bool focused = pane.IsFocused(node.Id);
                bool hovered = _owner._hoverId == node.Id;
                DrawStar(context, point, focused ? Colors.White : StarColor(known ? KindSlot(model.Kind) : StableHash(node.Id)), focused ? _tileCoreRadiusPixels * 1.4 : _tileCoreRadiusPixels);
                if (focused || hovered)
                {
                    context.DrawEllipse(null, focused ? _focusRingPen : _hoverRingPen, point, _tileCoreRadiusPixels * 2.6, _tileCoreRadiusPixels * 2.6);
                }

                if (texts.TryGetValue(node.Id, out var text) && boxes.TryGetValue(node.Id, out var box))
                {
                    // A dark plate behind the title keeps it readable if a faint link still passes under it.
                    context.DrawRectangle(_labelPlateBrush, null, new Rect(box.X - 2, box.Y - 1, box.Width + 4, box.Height + 2), 3, 3);
                    context.DrawText(text, new Point(box.X, box.Y));
                }
            }
        }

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

        /// <summary>Same id, same colour on every run (string.GetHashCode is randomised per process).</summary>
        internal static int StableHash(string id)
        {
            int hash = 17;
            foreach (char c in id)
            {
                hash = unchecked((hash * 31) + c);
            }

            return hash & 0x7fffffff;
        }

        private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
    }
}

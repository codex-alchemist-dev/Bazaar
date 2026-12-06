using System.Diagnostics;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Constellation.Vulkan;

/// <summary>
/// Vulkan backend for the Constellation view (doc 19, WP7).
/// Attach binds a <see cref="VulkanSwapchain"/> to the surface, and Draw clears and presents each frame.
/// Draw clears the background and draws the latest interpolated frame as instanced nodes. Each node takes its colour,
/// radius and ring width from its style: SetScene gives every node the default style,
/// and SetNodeStyles replaces that with explicit per-node styles (the adapter colours nodes by cluster this way).
/// Rendering is on demand: a <see cref="FramePacer"/> decides whether a frame is due, and <see cref="Draw"/> returns without
/// touching the GPU at a standstill. Scene, style, size and section changes and the input hooks wake it; the host sleeps for
/// <see cref="NextFrameDelay"/> (or until input) between draws.
/// The backend never claims a surface it did not bind, and reports why when it cannot draw.
/// </summary>
public sealed class VulkanConstellationRenderer : IConstellationRenderer, IConstellationOverlayTarget, IConstellationCameraTarget
{
    private Camera2D? _camera;

    /// <summary>Background colour cleared each frame until node drawing lands (RGBA, linear).</summary>
    private static readonly (float R, float G, float B, float A) _background = ConstellationNodeStyles.DefaultTheme.Background;

    /// <summary>Default node radius in screen pixels. Converted to world units at each draw from the live view (PR: node size in pixels).</summary>
    public const float DefaultNodeRadiusPixels = 5f;

    /// <summary>Default node colour (RGBA): a bright star-white that reads on the black night-sky ground.</summary>
    private const float _nodeRed = 0.92f;
    private const float _nodeGreen = 0.95f;
    private const float _nodeBlue = 1.00f;

    /// <summary>Radius of the default style in world units, updated from the view on each draw.</summary>
    private float _nodeRadiusWorld = 0.012f;

    /// <summary>True while the nodes use the default style; per-node styles from the adapter turn it off.</summary>
    private bool _stylesAreDefault = true;

    private readonly Lazy<VulkanProbeResult> _probe;
    private readonly Func<RenderSurface, (VulkanSwapchain? Swapchain, string Reason)> _createSwapchain;
    private readonly FrameSequencer _sequencer = new();
    private readonly FrameInterpolator _interpolator;
    private readonly NodeInstanceBuffer _instances = new();
    private NodeStyleTable? _styles;
    private NodeStylePalette? _palette;
    private int _dimensions;
    private float[] _positions = [];
    private VulkanSwapchain? _swapchain;
    private RenderScene? _scene;
    private int _widthPixels;
    private int _heightPixels;
    private readonly FramePacer _pacer;
    private readonly Func<TimeSpan> _clock;
    private byte[] _sectionBytes = [];
    private OverlayBuilder? _overlayBuilder;
    private readonly OverlayCanvas _overlay = new();
    private bool _disposed;

    public VulkanConstellationRenderer(
        Func<VulkanProbeResult>? probe = null,
        double frameBlendSeconds = 0.25,
        Func<RenderSurface, (VulkanSwapchain? Swapchain, string Reason)>? createSwapchain = null,
        VulkanConstellationRendererOptions? options = null)
    {
        options ??= new VulkanConstellationRendererOptions();
        long start = Stopwatch.GetTimestamp();
        _clock = options.Clock ?? (() => Stopwatch.GetElapsedTime(start));
        _pacer = new FramePacer(options.DisplayRefreshHz, _clock, options.Pacer);
        _pacer.Wake(); // the first frame after construction is always due
        _probe = new Lazy<VulkanProbeResult>(probe ?? VulkanProbe.Run);
        // One atlas for the renderer's life; each swapchain uploads its own copy to the GPU.
        IconAtlas? atlas = options.NodeIcons ? IconAtlas.Create(options.IconCellSize) : null;
        _createSwapchain = createSwapchain ?? (surface => VulkanSwapchain.TryCreate(surface, nodeIcons: options.NodeIcons, iconAtlas: atlas));
        _interpolator = new FrameInterpolator(frameBlendSeconds);
    }

    public RendererCapabilities Capabilities
    {
        get
        {
            VulkanProbeResult probe = _probe.Value;
            IReadOnlyList<string> devices = probe.Devices.Select(device => device.Name).ToList();
            IReadOnlyList<string> optional = probe.Devices.Any(device => device.MeshShaderExtension)
                ? ["mesh-shader"]
                : [];
            return new RendererCapabilities("vulkan", probe.InstanceApiVersion, devices, optional);
        }
    }

    public RenderAttachResult Attach(RenderSurface surface)
    {
        ThrowIfDisposed();
        if (_swapchain is not null)
        {
            return new RenderAttachResult(false, "A surface is already attached. Detach it before attaching another.");
        }

        VulkanProbeResult probe = _probe.Value;
        if (!probe.Available)
        {
            return new RenderAttachResult(false, probe.Reason);
        }

        (VulkanSwapchain? swapchain, string reason) = _createSwapchain(surface);
        if (swapchain is null)
        {
            return new RenderAttachResult(false, reason);
        }

        _swapchain = swapchain;
        if (_palette is not null)
        {
            swapchain.SetStyles(NodeStylePacking.Pack(_palette));
        }

        if (_sectionBytes.Length > 0)
        {
            swapchain.SetSections(_sectionBytes);
        }

        _pacer.Wake();
        _widthPixels = surface.WidthPixels;
        _heightPixels = surface.HeightPixels;
        return new RenderAttachResult(true, string.Empty);
    }

    public void SetScene(RenderScene scene)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(scene);
        _scene = scene;
        _stylesAreDefault = true;
        _styles = new NodeStyleTable(scene.NodeCount, DefaultStyle(_nodeRadiusWorld));
        RebuildPalette();
        _instances.Clear();
        _dimensions = 0;
        _sequencer.Reset();
        _interpolator.Reset();
        _pacer.Wake();
    }

    /// <summary>
    /// Sets the section rectangles drawn behind the nodes (from <see cref="SectionSet.Compute"/>), in the same world space as
    /// the node positions. Replaces the previous set; an empty list clears it. Wakes the pacer.
    /// </summary>
    public void SetSections(IReadOnlyList<SectionRect> sections)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(sections);
        _sectionBytes = SectionPacking.Pack(sections);
        _swapchain?.SetSections(_sectionBytes);
        _pacer.Wake();
    }

    /// <summary>What the frame pacer is doing now. Quality control reads this to trade rate for detail on small movement.</summary>
    public PacerMode PacerMode => _pacer.Mode;

    /// <summary>Frames actually drawn (not skipped by the pacer).</summary>
    public long FramesRendered { get; private set; }

    /// <summary>
    /// How long the host loop should wait before calling <see cref="Draw"/> again: null at a standstill (sleep until input or
    /// <see cref="RequestFrame"/>), <see cref="TimeSpan.Zero"/> when a frame is due now, otherwise the remaining delay.
    /// </summary>
    public TimeSpan? NextFrameDelay
    {
        get
        {
            FrameDue due = _pacer.NextFrameDue(_clock());
            return due.Kind switch
            {
                FrameDueKind.Skip => null,
                FrameDueKind.RenderNow => TimeSpan.Zero,
                _ => due.Delay,
            };
        }
    }

    /// <summary>Makes the next frame due now (data change, resize, anything the pacer cannot see) and starts the settle tail.</summary>
    public void RequestFrame() => _pacer.Wake();

    /// <summary>Reports camera input: a button or key press (0 pixels) or movement of the given size. Wakes at once from a standstill.</summary>
    public void OnCameraInput(float deltaPixels) => _pacer.OnInput(deltaPixels);

    /// <summary>Reports zoom input as a ratio (2 = twice as close). Large zooms count as big movement.</summary>
    public void OnZoomInput(float ratio) => _pacer.OnInput(_pacer.ZoomRatioToPixels(ratio));

    /// <summary>Sets the display's maximum refresh rate, for example when the window moves to another monitor.</summary>
    public void SetDisplayRefreshHz(double hz) => _pacer.DisplayRefreshHz = hz;

    /// <inheritdoc/>
    public void SetNodeStyles(NodeStyleTable styles)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(styles);
        if (_scene is null)
        {
            throw new InvalidOperationException("Set the scene before its node styles.");
        }

        if (styles.NodeCount != _scene.NodeCount)
        {
            throw new ArgumentException("The style table must have one entry per node of the scene.", nameof(styles));
        }

        _stylesAreDefault = false;
        _styles = styles;
        RebuildPalette();
        _pacer.Wake();
    }

    /// <summary>Rebuilds the palette from the current table and sends its packed styles to the swapchain, when one is attached.</summary>
    private void RebuildPalette()
    {
        if (_styles is null)
        {
            _palette = null;
            return;
        }

        _palette = NodeStylePalette.Build(_styles);
        _swapchain?.SetStyles(NodeStylePacking.Pack(_palette));
    }

    public bool SubmitFrame(RenderFrame frame, double nowSeconds)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(frame);
        if (_scene is null || frame.NodeCount != _scene.NodeCount)
        {
            return false;
        }

        if (!_sequencer.TryAccept(frame))
        {
            return false;
        }

        _dimensions = frame.Dimensions;
        _interpolator.Push(frame, nowSeconds);
        _pacer.Wake(); // the blend toward the new frame needs frames until it settles
        return true;
    }

    public void Resize(int widthPixels, int heightPixels)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(widthPixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(heightPixels);
        _widthPixels = widthPixels;
        _heightPixels = heightPixels;
        if (_swapchain is not null)
        {
            _ = _swapchain.Resize(widthPixels, heightPixels);
        }

        _pacer.Wake();
    }

    /// <summary>
    /// Clears the background, draws the interpolated node instances, and presents.
    /// Does nothing until a surface is attached, and nothing at a standstill: when the pacer says Skip, this returns without
    /// touching the GPU. Before the first accepted frame only the background is shown.
    /// </summary>
    public void Draw(double nowSeconds)
    {
        ThrowIfDisposed();
        if (_swapchain is null)
        {
            return;
        }

        if (!TryBeginFrame())
        {
            return;
        }

        ReadOnlySpan<float> positions = SamplePositions(nowSeconds);
        if (positions.IsEmpty || _palette is null)
        {
            _swapchain.SetOverlay(ReadOnlySpan<byte>.Empty);
            _ = _swapchain.Present(_background, ReadOnlySpan<byte>.Empty, 0, NodeView.Identity);
            return;
        }

        NodeView view = _camera is null
            ? FitView(positions, _dimensions)
            : ViewFromCamera(_camera, _widthPixels, _heightPixels);
        UpdateDefaultNodeRadius(WorldPerPixel(view, _heightPixels));
        _instances.Fill(positions, _dimensions, _palette!);
        _swapchain.SetOverlay(BuildOverlay(positions, view));
        _ = _swapchain.Present(_background, _instances.Bytes, _instances.InstanceCount, view);
    }

    /// <inheritdoc/>
    /// <remarks>The renderer reads the caller's instance at each draw. Null returns the view to <see cref="FitView"/>.</remarks>
    public void SetCamera(Camera2D? camera)
    {
        ThrowIfDisposed();
        _camera = camera;
        _pacer.Wake();
    }

    /// <inheritdoc/>
    public void CameraChanged()
    {
        ThrowIfDisposed();
        _pacer.Wake();
    }

    /// <summary>
    /// The node view for a camera at the surface size: clip = (point - centre) * 2 * zoom / size. This matches
    /// <see cref="Camera2D.WriteProjection"/>, so the GPU shows what the camera's own projection would show.
    /// </summary>
    internal static NodeView ViewFromCamera(Camera2D camera, int widthPixels, int heightPixels) =>
        new(camera.CenterX, camera.CenterY,
            2f * camera.Zoom / Math.Max(1, widthPixels),
            2f * camera.Zoom / Math.Max(1, heightPixels));

    /// <summary>
    /// Sets the builder that fills the overlay primitives (rings, edges, selection, tint) from the sampled positions at each
    /// draw. Null removes the overlay. Wakes the pacer so the overlay appears or changes at once.
    /// </summary>
    public void SetOverlay(OverlayBuilder? builder)
    {
        ThrowIfDisposed();
        _overlayBuilder = builder;
        _pacer.Wake();
    }

    /// <summary>
    /// World units per screen pixel for a view over a surface of the given height. Clip spans two units over the height and the
    /// view scales y by <see cref="NodeView.ScaleY"/>, so one pixel is 2 / (ScaleY * height) world units.
    /// </summary>
    internal static float WorldPerPixel(NodeView view, int heightPixels) =>
        heightPixels > 0 && view.ScaleY > 0f ? 2f / (view.ScaleY * heightPixels) : 1f;

    /// <summary>The node radius in world units for a radius in pixels at the given scale.</summary>
    internal static float NodeRadiusWorld(float radiusPixels, float worldPerPixel) => radiusPixels * worldPerPixel;

    private static NodeStyle DefaultStyle(float radiusWorld) => NodeStyle.Create(_nodeRed, _nodeGreen, _nodeBlue, 1f, radiusWorld);

    /// <summary>
    /// Keeps the default node radius at <see cref="DefaultNodeRadiusPixels"/> on screen: when the scale has moved, the default
    /// style table is rebuilt with the new world radius. Per-node styles from the adapter are left alone.
    /// </summary>
    private void UpdateDefaultNodeRadius(float worldPerPixel)
    {
        if (!_stylesAreDefault || _scene is null || worldPerPixel <= 0f)
        {
            return;
        }

        float radius = NodeRadiusWorld(DefaultNodeRadiusPixels, worldPerPixel);
        if (MathF.Abs(radius - _nodeRadiusWorld) <= radius * 1e-4f)
        {
            return;
        }

        _nodeRadiusWorld = radius;
        _styles = new NodeStyleTable(_scene.NodeCount, DefaultStyle(radius));
        RebuildPalette();
    }

    /// <summary>Runs the overlay builder over the positions and returns the packed vertices; empty when no builder is set.</summary>
    private ReadOnlySpan<byte> BuildOverlay(ReadOnlySpan<float> positions, NodeView view)
    {
        if (_overlayBuilder is null)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        _overlay.WorldPerPixel = WorldPerPixel(view, _heightPixels);
        _overlay.Clear();
        _overlayBuilder(positions, _dimensions, _overlay);
        return _overlay.Bytes;
    }

    /// <summary>Asks the pacer whether to draw; false at a standstill. When true, pacing restarts from this frame and the count rises.</summary>
    internal bool TryBeginFrame()
    {
        TimeSpan now = _clock();
        if (_pacer.NextFrameDue(now).Kind == FrameDueKind.Skip)
        {
            return false;
        }

        _pacer.OnFrameStarted(now);
        FramesRendered++;
        return true;
    }

    private ReadOnlySpan<float> SamplePositions(double nowSeconds)
    {
        if (!_interpolator.HasFrame || _dimensions == 0)
        {
            return ReadOnlySpan<float>.Empty;
        }

        int length = _interpolator.NodeCount * _dimensions;
        if (_positions.Length < length)
        {
            _positions = new float[length];
        }

        Span<float> destination = _positions.AsSpan(0, length);
        return _interpolator.Sample(nowSeconds, destination) ? destination : ReadOnlySpan<float>.Empty;
    }

    /// <summary>
    /// Scales the scene so the furthest node sits at 90% of the half-window, keeping world units square on screen.
    /// Positions are read as x, y (z is ignored for 3D input).
    /// </summary>
    private NodeView FitView(ReadOnlySpan<float> positions, int dimensions) =>
        FitViewFor(positions, dimensions, _widthPixels, _heightPixels);

    /// <summary>
    /// Frames the nodes' bounding box at the centre of the surface, with the furthest node at 90% of the half-window, keeping
    /// world units square on screen. Positions are read as x, y (z is ignored for 3D input). A layout that sits away from the
    /// origin is centred, not left in one corner.
    /// </summary>
    internal static NodeView FitViewFor(ReadOnlySpan<float> positions, int dimensions, int widthPixels, int heightPixels)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (int index = 0; index + 1 < positions.Length; index += dimensions)
        {
            minX = MathF.Min(minX, positions[index]);
            maxX = MathF.Max(maxX, positions[index]);
            minY = MathF.Min(minY, positions[index + 1]);
            maxY = MathF.Max(maxY, positions[index + 1]);
        }

        if (minX > maxX)
        {
            return NodeView.Identity;
        }

        float centreX = (minX + maxX) / 2f;
        float centreY = (minY + maxY) / 2f;
        float extent = MathF.Max(1e-6f, MathF.Max(MathF.Max(maxX - centreX, centreX - minX), MathF.Max(maxY - centreY, centreY - minY)));
        float scaleY = 0.9f / extent;
        float aspect = heightPixels > 0 && widthPixels > 0 ? (float)heightPixels / widthPixels : 1f;
        return new NodeView(centreX, centreY, scaleY * aspect, scaleY);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _swapchain?.Dispose();
        _swapchain = null;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

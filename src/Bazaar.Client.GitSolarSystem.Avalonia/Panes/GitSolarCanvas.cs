using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Constellation.Rendering;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.GitSolarSystem.Panes;

/// <summary>
/// The input layer and camera of the solar system. It draws nothing: the Vulkan backend draws the graph (<see cref="GitSolarGpu"/>,
/// owner 2026-12-06: no Skia). Positions come from the latest frame, eased by <see cref="FrameInterpolator"/>, for hit-testing.
/// Drag pans, the wheel zooms, and a click selects the nearest commit within 8 px.
/// The model stays out of this control: the pane view pushes the scene, frame and selection in through <see cref="Load"/>.
/// </summary>
public sealed class GitSolarCanvas : Control
{
    private const double _hitRadiusPixels = 8;
    private const double _dragThresholdPixels = 4;
    private const double _animationSeconds = 0.25;
    private const float _fitPaddingPixels = 24f;

    /// <summary>
    /// The render cadence of the solar system (about 60 frames a second), shared by the input layer and the Vulkan view. It is a
    /// frame clock, not a motion duration, so it is not a theme token.
    /// </summary>
    internal static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    private readonly FrameInterpolator _interpolator = new(_animationSeconds);
    private readonly Camera2D _camera = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private GitSolarScene? _scene;
    private RenderFrame? _frame;
    private bool _stale;
    private bool _needsFit;
    private float[] _sampled = [];
    private double _animateUntil;
    private Point? _pressAt;
    private Point _lastPointer;
    private bool _dragging;

    public GitSolarCanvas()
    {
        ClipToBounds = true;
        Focusable = false;
        _timer = new DispatcherTimer(FrameInterval, DispatcherPriority.Render, OnTimerTick);
    }

    /// <summary>The number of commits drawn: the node count of the frame in use, or 0 when no frame applies.</summary>
    public int NodeCount => _frame?.NodeCount ?? 0;

    /// <summary>True while the canvas shows the stale tint.</summary>
    public bool IsStale => _stale;

    /// <summary>The pan and zoom of the view.</summary>
    public Camera2D Camera => _camera;

    /// <summary>Raised with the sha of the commit a click selected.</summary>
    public event Action<string>? NodeClicked;

    /// <summary>
    /// Brings the canvas in line with the model. A new scene refits the view on the next render. A new frame starts an
    /// ease from the positions drawn now; the same frame object is not pushed twice.
    /// </summary>
    public void Load(GitSolarScene? scene, RenderFrame? frame, string? selectedSha, bool stale)
    {
        if (!ReferenceEquals(scene, _scene))
        {
            _scene = scene;
            _needsFit = scene is not null;
        }

        _stale = stale;

        if (frame is null)
        {
            _frame = null;
            _interpolator.Reset();
        }
        else if (!ReferenceEquals(frame, _frame))
        {
            _frame = frame;
            double now = Now();
            _interpolator.Push(frame, now);
            _animateUntil = now + _animationSeconds;
            StartTimerIfAnimating();
        }

        InvalidateVisual();
    }

    /// <summary>The screen point of a commit at the current sample, or null when the commit is not drawn.</summary>
    public Point? NodeScreenPosition(string sha)
    {
        if (_scene is null || !SamplePositions())
        {
            return null;
        }

        int index = IndexOfSha(sha);
        if (index < 0)
        {
            return null;
        }

        var (x, y) = _camera.WorldToScreen(_sampled[2 * index], _sampled[(2 * index) + 1], ViewWidth(), ViewHeight());
        return new Point(x, y);
    }

    /// <summary>The sha of the commit nearest to a screen point within 8 px, or null when none is that close.</summary>
    public string? HitTest(Point screenPoint)
    {
        if (_scene is null || !SamplePositions())
        {
            return null;
        }

        var (wx, wy) = _camera.ScreenToWorld((float)screenPoint.X, (float)screenPoint.Y, ViewWidth(), ViewHeight());
        float radius = (float)(_hitRadiusPixels / _camera.Zoom);
        int hit = GitSolarGeometry.NearestNode(_sampled, wx, wy, radius);
        return hit >= 0 && hit < _scene.Shas.Count ? _scene.Shas[hit] : null;
    }

    /// <summary>A click at a screen point: selects the nearest commit through <see cref="NodeClicked"/>. Used by the pointer release.</summary>
    public void ClickAt(Point screenPoint)
    {
        string? sha = HitTest(screenPoint);
        if (sha is not null)
        {
            NodeClicked?.Invoke(sha);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        StartTimerIfAnimating();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this);
        _pressAt = point;
        _lastPointer = point;
        _dragging = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressAt is not { } press)
        {
            return;
        }

        var point = e.GetPosition(this);
        if (!_dragging && Distance(press, point) >= _dragThresholdPixels)
        {
            _dragging = true;
        }

        if (_dragging)
        {
            _camera.PanPixels((float)(point.X - _lastPointer.X), (float)(point.Y - _lastPointer.Y));
            _lastPointer = point;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        bool click = _pressAt is not null && !_dragging;
        var release = e.GetPosition(this);
        _pressAt = null;
        _dragging = false;
        if (click)
        {
            ClickAt(release);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var point = e.GetPosition(this);
        _camera.ZoomAt((float)point.X, (float)point.Y, ViewWidth(), ViewHeight(), e.Delta.Y > 0 ? 1.1f : 1f / 1.1f);
        InvalidateVisual();
    }

    /// <summary>Samples the eased positions into the reusable buffer. Returns false when no frame applies.</summary>
    private bool SamplePositions()
    {
        if (_frame is null || !_interpolator.HasFrame)
        {
            return false;
        }

        int length = _frame.NodeCount * 2;
        if (_sampled.Length != length)
        {
            _sampled = new float[length];
        }

        if (!_interpolator.Sample(Now(), _sampled))
        {
            return false;
        }

        if (_needsFit && Bounds.Width >= 1 && Bounds.Height >= 1)
        {
            int width = ViewWidth();
            int height = ViewHeight();
            GitSolarViewFit fit = GitSolarGeometry.FitView(_frame.Positions.Span, width, height, _fitPaddingPixels);
            GitSolarGeometry.ApplyFit(_camera, fit, width, height);
            _needsFit = false;
        }

        return true;
    }

    private int IndexOfSha(string? sha)
    {
        if (_scene is null || sha is null)
        {
            return -1;
        }

        for (int i = 0; i < _scene.Shas.Count; i++)
        {
            if (string.Equals(_scene.Shas[i], sha, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private void StartTimerIfAnimating()
    {
        if (Now() < _animateUntil && !_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        InvalidateVisual();
        if (Now() >= _animateUntil)
        {
            _timer.Stop();
        }
    }

    private double Now() => _clock.Elapsed.TotalSeconds;

    private int ViewWidth() => (int)Math.Max(1, Bounds.Width);

    private int ViewHeight() => (int)Math.Max(1, Bounds.Height);

    private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
}

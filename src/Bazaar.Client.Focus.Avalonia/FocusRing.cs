using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Bazaar.Client.Focus.Avalonia;

/// <summary>
/// The region focus ring (doc 100 section 3.4). Mark each region's container with <see cref="SetRegion"/>, then
/// <see cref="Attach"/> a <see cref="RegionMap"/> to the window: the active region's container draws a ring of
/// <c>focus.ring.width</c> (default 2 px) in <c>color.focus.ring</c> (or <c>color.accent.default</c> when the theme has no ring
/// colour), and the others draw the hairline in <c>color.border.default</c>. The ring sits in the adorner layer over the container's
/// edge, so it never changes layout, and it hides while the container or an ancestor is hidden. It moves and does not animate its
/// colour (doc 93, desktop motion). Colours, width and radius come from theme tokens, so a theme switch recolours it live. Use it
/// from the UI thread only.
/// </summary>
public static class FocusRing
{
    /// <summary>Resource key of the active ring's brush.</summary>
    public const string RingBrushKey = "Bazaar.brush.color.focus.ring";

    /// <summary>Resource key of the brush used when the theme has no <see cref="RingBrushKey"/>.</summary>
    public const string AccentBrushKey = "Bazaar.brush.color.accent.default";

    /// <summary>Resource key of the inactive regions' hairline brush.</summary>
    public const string HairlineBrushKey = "Bazaar.brush.color.border.default";

    /// <summary>Resource key of the active ring's width in px.</summary>
    public const string RingWidthKey = "Bazaar.focus.ring.width";

    /// <summary>Resource key of the ring's corner radius, used when the container sets no corner radius of its own.</summary>
    public const string RadiusKey = "Bazaar.radius.md";

    /// <summary>Ring width when the theme has no <see cref="RingWidthKey"/>.</summary>
    public const double DefaultRingWidth = 2;

    /// <summary>Width of the inactive regions' hairline.</summary>
    public const double HairlineWidth = 1;

    /// <summary>Marks a control as the container of a region.</summary>
    public static readonly AttachedProperty<FocusRegion?> RegionProperty =
        AvaloniaProperty.RegisterAttached<Control, FocusRegion?>("Region", typeof(FocusRing));

    // Rings attached now, and the containers whose tree events are already hooked.
    private static readonly List<Session> _sessions = [];
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> _hooked = [];

#pragma warning disable CA1810 // The class handler must be registered before the first SetRegion; a static constructor guarantees it.
    static FocusRing() => RegionProperty.Changed.AddClassHandler<Control>(OnRegionChanged);
#pragma warning restore CA1810

    /// <summary>Marks <paramref name="container"/> as the container of <paramref name="region"/>.</summary>
    public static void SetRegion(Control container, FocusRegion region)
    {
        ArgumentNullException.ThrowIfNull(container);
        container.SetValue(RegionProperty, region);
    }

    /// <summary>The region <paramref name="container"/> is marked with, or null.</summary>
    public static FocusRegion? GetRegion(Control container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return container.GetValue(RegionProperty);
    }

    /// <summary>Removes the region mark from <paramref name="container"/>; its ring goes away.</summary>
    public static void ClearRegion(Control container)
    {
        ArgumentNullException.ThrowIfNull(container);
        container.ClearValue(RegionProperty);
    }

    /// <summary>
    /// Draws the rings of the region containers inside <paramref name="root"/> (usually the window) from <paramref name="map"/>,
    /// including containers added to the tree later. Dispose the result to remove the rings; when <paramref name="root"/> is a window
    /// or other top level, closing it disposes the result too.
    /// </summary>
    public static IDisposable Attach(RegionMap map, Control root)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(root);
        var session = new Session(map, root);
        _sessions.Add(session);
        session.Scan();
        return session;
    }

    /// <summary>The ring drawn over <paramref name="container"/> by an attached ring, or null. For tests and diagnostics.</summary>
    internal static Border? RingOf(Control container)
    {
        foreach (var session in _sessions)
        {
            if (session.RingOf(container) is { } ring) return ring;
        }

        return null;
    }

    private static void OnRegionChanged(Control container, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is not null && !_hooked.TryGetValue(container, out _))
        {
            _hooked.Add(container, new object());
            container.AttachedToVisualTree += (_, _) => Notify(container);
            container.DetachedFromVisualTree += (_, _) => Notify(container);
        }

        Notify(container);
    }

    private static void Notify(Control container)
    {
        foreach (var session in _sessions.ToArray())
        {
            session.Consider(container);
        }
    }

    private sealed class Session(RegionMap map, Control root) : IDisposable
    {
        private readonly Dictionary<Control, Ring> _rings = [];
        private bool _disposed;

        public void Scan()
        {
            map.ActiveChanged += OnActiveChanged;
            if (root is TopLevel topLevel) topLevel.Closed += OnRootClosed;
            Consider(root);
            foreach (var visual in root.GetVisualDescendants())
            {
                if (visual is Control control) Consider(control);
            }
        }

        public Border? RingOf(Control container) => _rings.TryGetValue(container, out var ring) ? ring.Adorner : null;

        // Tracks the container when it is marked and in the root's tree, and drops it otherwise.
        public void Consider(Control container)
        {
            if (_disposed) return;
            var region = GetRegion(container);
            var inside = region is not null
                && container.IsAttachedToVisualTree()
                && (ReferenceEquals(container, root) || root.IsVisualAncestorOf(container));
            if (!inside)
            {
                if (_rings.Remove(container, out var gone)) gone.Dispose();
                return;
            }

            if (_rings.TryGetValue(container, out var ring))
            {
                ring.Apply();
                return;
            }

            if (Ring.Create(container, map) is { } created) _rings[container] = created;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            map.ActiveChanged -= OnActiveChanged;
            if (root is TopLevel topLevel) topLevel.Closed -= OnRootClosed;
            _sessions.Remove(this);
            foreach (var ring in _rings.Values) ring.Dispose();
            _rings.Clear();
        }

        private void OnRootClosed(object? sender, EventArgs e) => Dispose();

        private void OnActiveChanged(object? sender, EventArgs e)
        {
            foreach (var ring in _rings.Values) ring.Apply();
        }
    }

    // One container's ring: a border in the adorner layer that follows the container's bounds and visibility.
    private sealed class Ring : IDisposable
    {
        private readonly Control _container;
        private readonly RegionMap _map;
        private readonly AdornerLayer _layer;
        private readonly List<IDisposable> _subscriptions = [];
        private IBrush? _ringBrush;
        private IBrush? _accentBrush;
        private IBrush? _hairlineBrush;
        private double _ringWidth = DefaultRingWidth;
        private CornerRadius? _radius;

        private Ring(Control container, RegionMap map, AdornerLayer layer)
        {
            _container = container;
            _map = map;
            _layer = layer;
            Adorner = new Border { IsHitTestVisible = false, Background = null, Focusable = false };
            AdornerLayer.SetAdornedElement(Adorner, container);
            layer.Children.Add(Adorner);

            Watch(RingBrushKey, v => _ringBrush = v as IBrush);
            Watch(AccentBrushKey, v => _accentBrush = v as IBrush);
            Watch(HairlineBrushKey, v => _hairlineBrush = v as IBrush);
            Watch(RingWidthKey, v => _ringWidth = v is double d && d > 0 ? d : DefaultRingWidth);
            Watch(RadiusKey, v => _radius = v is double r && r >= 0 ? new CornerRadius(r) : null);
            container.PropertyChanged += OnContainerPropertyChanged;
            // Hiding an ancestor (a compact layout hides whole columns) raises no event on the container, but it runs a layout pass.
            container.LayoutUpdated += OnLayoutUpdated;
            Apply();
        }

        public Border Adorner { get; }

        // No adorner layer means the window has no template to host one (for example a bare TopLevel); then there is no ring.
        public static Ring? Create(Control container, RegionMap map) =>
            AdornerLayer.GetAdornerLayer(container) is { } layer ? new Ring(container, map, layer) : null;

        public void Apply()
        {
            var region = GetRegion(_container);
            var active = region is not null && _map.Active == region;
            Adorner.IsVisible = _container.IsEffectivelyVisible;
            Adorner.CornerRadius = ContainerRadius() ?? _radius ?? default;
            Adorner.BorderThickness = new Thickness(active ? _ringWidth : HairlineWidth);
            Adorner.BorderBrush = active ? _ringBrush ?? _accentBrush : _hairlineBrush;
        }

        // A container that sets its own corner radius keeps the ring on its edge; otherwise the ring takes radius.md.
        private CornerRadius? ContainerRadius() =>
            _container is Border or TemplatedControl && _container.IsSet(Border.CornerRadiusProperty)
                ? _container.GetValue(Border.CornerRadiusProperty)
                : null;

        public void Dispose()
        {
            _container.PropertyChanged -= OnContainerPropertyChanged;
            _container.LayoutUpdated -= OnLayoutUpdated;
            foreach (var subscription in _subscriptions) subscription.Dispose();
            _subscriptions.Clear();
            _layer.Children.Remove(Adorner);
        }

        private void OnContainerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Border.CornerRadiusProperty) Apply();
        }

        private void OnLayoutUpdated(object? sender, EventArgs e) => Adorner.IsVisible = _container.IsEffectivelyVisible;

        private void Watch(string key, Action<object?> store) =>
            _subscriptions.Add(_container.GetResourceObservable(key).Subscribe(new Observer(value =>
            {
                store(value);
                Apply();
            })));
    }

    private sealed class Observer(Action<object?> next) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => next(value);
    }
}

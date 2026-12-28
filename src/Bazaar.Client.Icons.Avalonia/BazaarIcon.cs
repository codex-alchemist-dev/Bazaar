using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Media;

namespace Bazaar.Client.Icons.Avalonia;

/// <summary>
/// Draws one line icon from <see cref="IconCatalog"/> (docs/design/100 section 4, Icons): the kind's geometry, parsed once and cached, scaled
/// from the 24 unit grid to <see cref="Size"/> and stroked at 1.75 × Size / 24 with round caps and joins and no fill. The colour is
/// <see cref="Foreground"/>, inherited like text, so an icon takes the text colour of whatever holds it; bind it to a theme brush such as
/// <c>Bazaar.brush.color.text.secondary</c> or a state colour to change it. The accessibility tree sees an image named after the kind,
/// unless <see cref="IsDecorative"/> hides it.
/// </summary>
public class BazaarIcon : Control
{
    /// <summary>The icon to draw.</summary>
    public static readonly StyledProperty<IconKind> KindProperty = AvaloniaProperty.Register<BazaarIcon, IconKind>(nameof(Kind));

    /// <summary>The side of the square the icon fills, in device-independent pixels. Common sizes are 14, 16, 20 and 24.</summary>
    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<BazaarIcon, double>(nameof(Size), 16, validate: s => double.IsFinite(s) && s >= 0);

    /// <summary>The stroke colour; inherited like the text foreground, so the icon matches the text around it.</summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<BazaarIcon>();

    /// <summary>True when the icon only decorates a labelled control, so the accessibility tree skips it.</summary>
    public static readonly StyledProperty<bool> IsDecorativeProperty = AvaloniaProperty.Register<BazaarIcon, bool>(nameof(IsDecorative));

    private static readonly ConcurrentDictionary<IconKind, Geometry> _geometries = new();

    private IBrush? _penBrush;
    private Pen? _pen;
    private IDisposable? _automationName;
    private IDisposable? _automationView;

    static BazaarIcon()
    {
        AffectsRender<BazaarIcon>(KindProperty, SizeProperty, ForegroundProperty);
        AffectsMeasure<BazaarIcon>(SizeProperty);
    }

    /// <summary>Creates an icon of the default kind and size, named for the accessibility tree.</summary>
    public BazaarIcon() => UpdateAutomation();

    /// <inheritdoc cref="KindProperty"/>
    public IconKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <inheritdoc cref="SizeProperty"/>
    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    /// <inheritdoc cref="ForegroundProperty"/>
    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <inheritdoc cref="IsDecorativeProperty"/>
    public bool IsDecorative
    {
        get => GetValue(IsDecorativeProperty);
        set => SetValue(IsDecorativeProperty, value);
    }

    /// <summary>The stroke width the icon is drawn with at its current size: 1.75 × Size / 24.</summary>
    public double StrokeThickness => IconCatalog.StrokeWidthFor(Size);

    /// <summary>
    /// A copy of the geometry of <paramref name="kind"/> on the 24 unit grid, for a caller that draws the icon itself; scale it to draw it at
    /// another size, and stroke it with <see cref="IconCatalog.StrokeWidth"/> before the scale.
    /// </summary>
    public static Geometry GeometryFor(IconKind kind) => CachedGeometry(kind).Clone();

    // Parsed once per kind and shared by every icon of that kind, so it never leaves this assembly.
    internal static Geometry CachedGeometry(IconKind kind) =>
        _geometries.GetOrAdd(kind, static k => StreamGeometry.Parse(IconCatalog.PathData(k)));

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        // Size sets the icon; a smaller layout slot shrinks it to fit rather than letting it spill over its neighbours.
        var brush = Foreground;
        var size = Math.Min(Size, Math.Min(Bounds.Width, Bounds.Height));
        if (brush is null || size <= 0)
        {
            return;
        }

        var kind = Kind;
        var scale = size / IconCatalog.GridSize;
        var transform = Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        using (context.PushTransform(transform))
        {
            context.DrawGeometry(IconCatalog.IsSolid(kind) ? brush : null, PenFor(brush), CachedGeometry(kind));
        }
    }

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty || change.Property == IsDecorativeProperty)
        {
            UpdateAutomation();
        }
    }

    /// <inheritdoc/>
    protected override AutomationPeer OnCreateAutomationPeer() => new IconAutomationPeer(this);

    // The pen strokes the 24 unit geometry before the size transform, so its width scales with the icon to 1.75 × Size / 24.
    private Pen PenFor(IBrush brush)
    {
        if (_pen is null || !ReferenceEquals(_penBrush, brush))
        {
            _pen = new Pen(brush, IconCatalog.StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            _penBrush = brush;
        }

        return _pen;
    }

    // Style priority, so a name or view a caller sets directly still wins. Each style-priority write adds a value layer that only its
    // handle removes, so the previous layer is disposed before the next one is set.
    private void UpdateAutomation()
    {
        var decorative = IsDecorative;
        _automationName?.Dispose();
        _automationView?.Dispose();
        _automationName = SetValue(AutomationProperties.NameProperty, decorative ? null : IconCatalog.DisplayName(Kind), BindingPriority.Style);
        _automationView = SetValue(
            AutomationProperties.AccessibilityViewProperty,
            decorative ? AccessibilityView.Raw : AccessibilityView.Default,
            BindingPriority.Style);
    }

    private sealed class IconAutomationPeer(BazaarIcon owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }
}

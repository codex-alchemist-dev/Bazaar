using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Mobile;

/// <summary>
/// Draws the radial menu around the point where the press began: a centre disc labelled for dictation and one label per sector,
/// with the sector under the finger highlighted. It draws only; <see cref="RadialMenu"/> decides what a release does.
/// </summary>
/// <remarks>
/// Every disc is translucent chrome (doc 93 Materials; doc 101 section 6.1): the theme's material tint at <c>material.opacity</c> over
/// the screen behind, with a control edge and primary text in the phone body size, and opaque (<c>material.fallback.sheet</c>) when
/// transparency is reduced (<see cref="Bazaar.Client.Motion.Avalonia.PhoneMaterial.OpaqueProperty"/>) or the theme's material is opaque.
/// The disc under the finger, and the centre while dictation is live, takes the accent with the on-accent text: the accent marks the
/// person's own selection (doc 101 section 1.1). Colours come from theme resources by name and follow a theme switch live.
/// </remarks>
public sealed class RadialMenuView : Canvas
{
    public const string CentreLabel = "Dictate";

    /// <summary>
    /// The theme resource key for the tint of the sector and centre surface (doc 93: views name tokens, never literals), drawn at
    /// <c>material.opacity</c>.
    /// </summary>
    public const string SurfaceToken = PhoneMaterial.TintKey;

    /// <summary>The theme resource key for the label text.</summary>
    public const string TextToken = "Bazaar.brush.color.text.primary";

    /// <summary>The theme resource key for the edge round each disc: the control edge, so a disc reads over any content (doc 101 section 2).</summary>
    public const string BorderToken = "Bazaar.brush.color.border.strong";

    /// <summary>The theme resource key for the fill of the disc under the finger.</summary>
    public const string HighlightToken = "Bazaar.brush.color.accent.default";

    /// <summary>The theme resource key for the label text on the highlighted disc.</summary>
    public const string HighlightTextToken = "Bazaar.brush.color.text.on.accent";

    private readonly RadialGeometry _geometry;
    private readonly IReadOnlyList<string> _sectorIds;
    private readonly List<Border> _sectorViews = [];
    private readonly Border _centre;
    private readonly HashSet<Border> _lit = [];

    public RadialMenuView(IReadOnlyList<string> sectorIds, RadialGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(sectorIds);
        ArgumentNullException.ThrowIfNull(geometry);
        _sectorIds = sectorIds;
        _geometry = geometry;
        IsHitTestVisible = false;

        _centre = Label(CentreLabel, geometry.CentreRadiusDp * 2);
        Place(_centre, new GesturePoint(0, 0), geometry.CentreRadiusDp * 2);
        // The geometry sizes and spaces the sector discs, so each one is a separate target clear of the centre (doc 93, 48 dp targets).
        for (var i = 0; i < sectorIds.Count; i++)
        {
            var view = Label(sectorIds[i], geometry.SectorDiameterDp);
            Place(view, geometry.SectorCentre(i), geometry.SectorDiameterDp);
            _sectorViews.Add(view);
        }
    }

    /// <summary>The sector currently highlighted, or null when the finger is in the centre or outside.</summary>
    public string? HighlightedSector { get; private set; }

    /// <summary>True while the centre is lit: dictation is live.</summary>
    public bool CentreLit { get; private set; }

    /// <summary>Lights the sector or the centre under the finger. The brushes come from the theme resources by name.</summary>
    public void Highlight(RadialSlot slot, bool dictating)
    {
        HighlightedSector = slot.Kind == RadialSlotKind.Sector ? slot.SectorId : null;
        CentreLit = dictating;
        for (var i = 0; i < _sectorViews.Count; i++)
        {
            Remark(_sectorViews[i], string.Equals(_sectorIds[i], HighlightedSector, StringComparison.Ordinal));
        }

        Remark(_centre, dictating);
    }

    // Highlight runs on every pointer move, so a disc is re-bound only when its lit state actually changes.
    private void Remark(Border border, bool on)
    {
        if (on ? _lit.Add(border) : _lit.Remove(border))
        {
            Mark(border, on);
        }
    }

    private static void Mark(Border border, bool on)
    {
        if (on)
        {
            Bind(border, Border.BackgroundProperty, HighlightToken);
        }
        else
        {
            PhoneMaterial.Bind(border, Border.BackgroundProperty, PhoneSurface.Radial, SurfaceToken);
        }

        Bind(border, Border.BorderBrushProperty, on ? HighlightToken : BorderToken);
        if (border.Child is TextBlock label)
        {
            label.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            Bind(label, TextBlock.ForegroundProperty, on ? HighlightTextToken : TextToken);
        }
    }

    private static void Bind(Control target, AvaloniaProperty<IBrush?> property, string key) =>
        target.Bind(property, target.GetResourceObservable(key));

    private static Border Label(string text, double size)
    {
        var disc = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            BorderThickness = new Thickness(1),
            Child = ThemeVisuals.PhoneBodyType(new TextBlock
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
            }),
        };
        Mark(disc, on: false);
        return disc;
    }

    // Offsets are from the menu origin; the origin is the canvas' own (0, 0), so the whole view is moved to the press point.
    private void Place(Border view, GesturePoint offset, double size)
    {
        SetLeft(view, offset.X - (size / 2));
        SetTop(view, offset.Y - (size / 2));
        Children.Add(view);
    }
}

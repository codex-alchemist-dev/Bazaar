using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;

namespace Bazaar.Ex.Head;

/// <summary>
/// The key layer's place inside the main window (doc 100 section 3.1: the palette opens inside the main window, a layer over the
/// centre). It moves the window's content into a grid and lays three things over it: a sheet layer (a scrim in the theme's ink at
/// <c>material.scrim.opacity</c> under the palette or the remap screen, centred in the upper third), the which-key strip anchored above
/// the status bar, and the screen-reader live region. When the head replaces the window content later, the new content moves under
/// the layer too, so the overlays survive a recomposition.
/// </summary>
public sealed class MnemonicLayer
{
    private readonly ContentControl _host;
    private readonly Grid _root = new();

    // The content's own visual layers, so adorners drawn for the content (the shell's focus ring) sit under the scrim, the palette and
    // which-key instead of on top of them in the window's layer.
    private readonly VisualLayerManager _content = new();
    private readonly Grid _sheetLayer = new() { IsVisible = false };
    private readonly Border _scrim = new();
    private readonly Panel _sheets = new();
    private readonly Border _whichKeySlot = new() { VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false };
    private readonly Dictionary<Control, Control> _shown = [];
    private bool _moving;

    private MnemonicLayer(ContentControl host)
    {
        _host = host;
        _scrim.Ink().Number(Visual.OpacityProperty, "material.scrim.opacity");
        _scrim.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_scrim).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                ScrimPressed?.Invoke(this, EventArgs.Empty);
            }
        };
        _sheetLayer.Children.Add(_scrim);
        _sheetLayer.Children.Add(_sheets);
        _root.Children.Add(_content);
        _root.Children.Add(_sheetLayer);
        _root.Children.Add(_whichKeySlot);
        _root.Children.Add(LiveRegion.Control);
        _root.SizeChanged += (_, _) => Place();
        _root.With((_, _) => Place(), "space.sm", "space.xl", "space.xxl", "layout.statusbar.height");
    }

    /// <summary>The screen-reader live region the key layer speaks through.</summary>
    public MnemonicLiveRegion LiveRegion { get; } = new();

    /// <summary>The grid that now holds the window content and the overlays.</summary>
    public Grid Root => _root;

    /// <summary>The content the head put in the window, now the first child of <see cref="Root"/>.</summary>
    public Control? Content => _content.Child;

    /// <summary>True while a sheet (palette or remap screen) is shown.</summary>
    public bool IsSheetOpen => _shown.Count > 0;

    /// <summary>The which-key view shown now, or null.</summary>
    public Control? WhichKey => _whichKeySlot.Child;

    /// <summary>The person pressed the scrim around a sheet: the shell closes what it shows.</summary>
    public event EventHandler? ScrimPressed;

    /// <summary>Moves <paramref name="host"/>'s content under a new layer and keeps it there when the content is replaced.</summary>
    public static MnemonicLayer Install(ContentControl host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var layer = new MnemonicLayer(host);
        layer.Adopt(host.Content as Control);
        host.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty && !layer._moving && !ReferenceEquals(host.Content, layer._root))
            {
                layer.Adopt(host.Content as Control);
            }
        };
        return layer;
    }

    /// <summary>
    /// A raised frame for a sheet that has no chrome of its own (the remap screen): the overlay surface, the large radius, a hairline in
    /// <c>color.border.default</c> and the large padding.
    /// </summary>
    public static Border Frame(Control child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return new Border { Child = child, BorderThickness = new Thickness(1), ClipToBounds = true, MaxWidth = MnemonicPaletteView.SheetMaxWidth }
            .Brush(Border.BackgroundProperty, "color.surface.overlay")
            .Brush(Border.BorderBrushProperty, "color.border.default")
            .Radius("radius.lg")
            .With((b, v) => b.Padding = new Thickness(v("space.lg")), "space.lg");
    }

    /// <summary>Shows <paramref name="sheet"/> over the scrim. With <paramref name="framed"/>, it sits in a <see cref="Frame"/> first.</summary>
    public void ShowSheet(Control sheet, bool framed = false)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (_shown.ContainsKey(sheet))
        {
            return;
        }

        var placed = framed ? Frame(sheet) : sheet;
        placed.HorizontalAlignment = HorizontalAlignment.Stretch;
        placed.VerticalAlignment = VerticalAlignment.Top;
        _shown[sheet] = placed;
        _sheets.Children.Add(placed);
        _sheetLayer.IsVisible = true;
        Place();
    }

    /// <summary>Removes <paramref name="sheet"/>; the scrim goes with the last one.</summary>
    public void HideSheet(Control sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (_shown.Remove(sheet, out var placed))
        {
            _sheets.Children.Remove(placed);
        }

        _sheetLayer.IsVisible = _shown.Count > 0;
    }

    /// <summary>Shows <paramref name="view"/> as the which-key strip above the status bar, replacing any shown now.</summary>
    public void ShowWhichKey(Control view)
    {
        ArgumentNullException.ThrowIfNull(view);
        _whichKeySlot.Child = view;
        _whichKeySlot.IsVisible = true;
        Place();
    }

    /// <summary>Hides the which-key strip.</summary>
    public void HideWhichKey()
    {
        _whichKeySlot.Child = null;
        _whichKeySlot.IsVisible = false;
    }

    // Puts new window content under the layer, in its layer manager in the first grid cell, and the layer in the window.
    private void Adopt(Control? content)
    {
        _moving = true;
        try
        {
            if (!ReferenceEquals(_host.Content, _root))
            {
                _host.Content = null;
            }

            _content.Child = content;
            _host.Content = _root;
        }
        finally
        {
            _moving = false;
        }
    }

    // Sheets: centred, at most the sheet width, with their top in the upper third. Which-key: the width of the window less the side
    // margins, its bottom one small step above the status bar.
    private void Place()
    {
        var height = _root.Bounds.Height;
        var side = Length("space.xl");
        var top = Math.Max(Length("space.xxl"), height / 6);
        foreach (var placed in _sheets.Children)
        {
            placed.Margin = new Thickness(side, top, side, side);
            placed.MaxHeight = Math.Max(0, height - top - side);
        }

        var bottom = Length("layout.statusbar.height") + Length("space.sm");
        _whichKeySlot.Margin = new Thickness(side, side, side, bottom);
        if (height > 0)
        {
            _whichKeySlot.MaxHeight = Math.Max(0, height - bottom - top);
        }
    }

    private double Length(string token) =>
        _root.TryFindResource("Bazaar." + token, out var value) && value is double d ? d : 0;
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;

namespace Bazaar.Client.Skills.Avalonia;

// The Skills, Vault and Settings panes each carry a copy of RowSelection and PaneBlocks below (revamp unit B8): ThemeVisuals has no
// list-detail block, and the three projects share no view library. Keep those copies in step. ListDetail itself differs here: the
// Skills pane has its own narrow layout in doc 99 section 3.8 (one column, the detail below the list), the other two do not.

/// <summary>
/// The Skills pane's list-plus-detail layout (doc 99 section 3.8 "Layout", doc 100 section 4, doc 101 section 1.1). Wide: the list
/// column (about a third of the pane, between the sidebar and side-sheet widths) on the left and the selected version on the right,
/// split by a subtle hairline, each scrolling on its own. Below <see cref="NarrowWidth"/> (the pane beside the chat): one column, the
/// detail below the list under a hairline, the whole column scrolling as one, and opening a row (<see cref="OpenDetail"/>) scrolls the
/// detail into view. The parts never change parent, only their grid cells, so focus survives a resize.
/// </summary>
internal sealed class ListDetail : Border
{
    /// <summary>Below this width the pane is one column with the detail below the list (doc 99 section 3.8: "Below 820 pixels").</summary>
    internal const double NarrowWidth = 820;

    // The list column's share of a wide pane, before the sidebar and side-sheet widths clamp it.
    private const double _listShare = 0.36;

    private readonly Grid _grid = new();
    private readonly ScrollViewer _column;
    private readonly DockPanel _list;
    private readonly Border _divider;
    private readonly Border _detail;
    private double _width;
    private double _minList;
    private double _maxList;
    private bool _scrollToDetail;

    /// <param name="listHeader">Stays at the top of the list column (a heading, a search box).</param>
    /// <param name="listBody">Scrolls under the header; rows sit flush to the column edges.</param>
    /// <param name="detail">The detail content; it gets the pane's reading margins.</param>
    internal ListDetail(Control listHeader, Control listBody, Control detail)
    {
        // The header lines up with the row text (the rows' medium side space) and sits a large space below the pane's top edge.
        var header = new Border { Child = listHeader };
        double side = 0, top = 0;
        void Pad() => header.Padding = new Thickness(side, top, side, top / 2);
        ThemeBinding.BindLength(header, "space.md", x => { side = x; Pad(); });
        ThemeBinding.BindLength(header, "space.lg", x => { top = x; Pad(); });
        DockPanel.SetDock(header, Dock.Top);
        ListScroller = new ScrollViewer { Content = listBody };
        _list = new DockPanel { Children = { header, ListScroller } };

        _divider = new Border { IsHitTestVisible = false };
        ThemeBinding.BindBrush(_divider, BackgroundProperty, "color.border.subtle");

        var margin = new Border { Child = detail };
        ThemeBinding.BindPadding(margin, "space.xl", "space.lg");
        DetailScroller = new ScrollViewer { Content = margin };
        _detail = new Border { Child = DetailScroller };

        _grid.Children.Add(_list);
        _grid.Children.Add(_divider);
        _grid.Children.Add(_detail);
        // The one-column layout scrolls as a whole; the wide layout turns this scroller off so each column scrolls on its own.
        _column = new ScrollViewer { Content = _grid, Name = "SkillsColumn", HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Child = _column;
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.background.surface");
        ThemeBinding.BindLength(this, "layout.sidebar.width.expanded", x => { _minList = x; Arrange(); });
        ThemeBinding.BindLength(this, "layout.sheet.side.width", x => { _maxList = x; Arrange(); });
        SizeChanged += (_, e) =>
        {
            _width = e.NewSize.Width;
            Arrange();
        };
        LayoutUpdated += (_, _) => ScrollToDetail();
        Arrange();
    }

    /// <summary>The list column's scroller (in the one-column layout it grows with the list and the whole column scrolls).</summary>
    internal ScrollViewer ListScroller { get; }

    /// <summary>The detail column's scroller (in the one-column layout it grows with the detail and the whole column scrolls).</summary>
    internal ScrollViewer DetailScroller { get; }

    /// <summary>The scroller of the one-column layout; it does not scroll in the wide layout.</summary>
    internal ScrollViewer Column => _column;

    /// <summary>The detail's top edge in the one-column layout, measured from the top of the column.</summary>
    internal double DetailTop => _detail.Bounds.Top;

    /// <summary>True below <see cref="NarrowWidth"/>: one column, the detail below the list. A pane not measured yet counts as wide.</summary>
    internal bool IsNarrow => _width > 0 && _width < NarrowWidth;

    /// <summary>A row was opened: in the one-column layout the detail scrolls into view once the layout has settled; wide, nothing moves.</summary>
    internal void OpenDetail()
    {
        _scrollToDetail = IsNarrow;
        ScrollToDetail();
    }

    // Runs after each layout pass while a scroll is owed, so the detail's position is the laid-out one.
    private void ScrollToDetail()
    {
        if (!_scrollToDetail || !IsNarrow || _detail.Bounds.Height <= 0)
        {
            return;
        }

        _scrollToDetail = false;
        _column.Offset = new Vector(0, _detail.Bounds.Top);
    }

    private void Arrange()
    {
        if (!IsNarrow)
        {
            var share = _width > 0 ? _width * _listShare : _maxList;
            var list = _maxList > 0 ? Math.Clamp(share, Math.Min(_minList, _maxList), _maxList) : share;
            Cells(
                columns: [list > 0 ? new GridLength(list) : GridLength.Auto, new GridLength(1), GridLength.Star],
                rows: [GridLength.Star]);
            Place(_list, 0, 0);
            Place(_divider, 0, 1);
            Place(_detail, 0, 2);
            _column.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _column.Offset = default;
            // A scroll owed to a row opened while narrow is dropped: it must not fire on a later return to the narrow layout.
            _scrollToDetail = false;
            return;
        }

        Cells(columns: [GridLength.Star], rows: [GridLength.Auto, new GridLength(1), GridLength.Auto]);
        Place(_list, 0, 0);
        Place(_divider, 1, 0);
        Place(_detail, 2, 0);
        _column.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
    }

    // Replaces the grid's rows and columns only when their sizes change, so a resize inside one layout does not rebuild them.
    private void Cells(GridLength[] columns, GridLength[] rows)
    {
        if (!_grid.ColumnDefinitions.Select(c => c.Width).SequenceEqual(columns))
        {
            _grid.ColumnDefinitions.Clear();
            foreach (var width in columns) _grid.ColumnDefinitions.Add(new ColumnDefinition(width));
        }

        if (!_grid.RowDefinitions.Select(r => r.Height).SequenceEqual(rows))
        {
            _grid.RowDefinitions.Clear();
            foreach (var height in rows) _grid.RowDefinitions.Add(new RowDefinition(height));
        }
    }

    private static void Place(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
    }
}

/// <summary>
/// A pane list as an <see cref="ISelectable"/> for the panes region (doc 100 section 3.3): <c>j</c>/<c>k</c> select a row, <c>Enter</c>
/// opens it. The pane supplies how many rows there are, which is selected, and what selecting and opening do; it calls
/// <see cref="Raise"/> after its rows change.
/// </summary>
internal sealed class RowSelection(Func<int> count, Func<int> selected, Action<int> select, Action activate) : ISelectable
{
    /// <inheritdoc />
    public int Count => count();

    /// <inheritdoc />
    public int Selected => selected();

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void Select(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        select(index);
    }

    /// <inheritdoc />
    public void Activate()
    {
        var index = Selected;
        if (index >= 0 && index < Count)
        {
            activate();
        }
    }

    /// <summary>Tells the region map the rows or the selection changed.</summary>
    internal void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

/// <summary>Small pieces the three panes share that ThemeVisuals does not have.</summary>
internal static class PaneBlocks
{
    /// <summary>
    /// Wraps a <see cref="ListRow"/> in a flat button, so the row takes keyboard focus, Enter and Space, and reads as a button to
    /// assistive tech. The row draws hover, press and selection itself; the button adds only the keyboard focus ring.
    /// </summary>
    internal static Button RowButton(Control row, string? name, string automationName)
    {
        var button = new Button
        {
            Name = name,
            Content = row,
            Padding = default,
            BorderThickness = default,
            CornerRadius = default,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        button.Classes.Add("subtle");
        foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBackgroundDisabled" })
        {
            button.Resources[key] = Brushes.Transparent;
        }

        AutomationProperties.SetName(button, automationName);
        return button;
    }

    /// <summary>A decorative line icon in the secondary text colour, at the default 16 px.</summary>
    internal static BazaarIcon Icon(IconKind kind)
    {
        var icon = new BazaarIcon { Kind = kind, IsDecorative = true };
        ThemeBinding.BindBrush(icon, BazaarIcon.ForegroundProperty, "color.text.secondary");
        return icon;
    }

    /// <summary>A search box sunk into its surface (<c>color.surface.sunken</c>) with a search glyph inside its left edge.</summary>
    internal static TextBox SearchBox(string placeholder, string automationName)
    {
        var box = ThemeVisuals.Input(new TextBox { PlaceholderText = placeholder, InnerLeftContent = Inset(Icon(IconKind.Search)) });
        Sink(box);
        AutomationProperties.SetName(box, automationName);
        return box;
    }

    /// <summary>Paints a text box on <c>color.surface.sunken</c> in every state, so it reads as a well; the edge keeps the theme's input border.</summary>
    internal static TextBox Sink(TextBox box)
    {
        Follow(box, "color.surface.sunken", "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        return box;
    }

    /// <summary>
    /// Metadata in its own positions (doc 101 section 1.1, no joined meta strings): one row per fact, the label in secondary text on the
    /// left, the value on the right.
    /// </summary>
    internal static Grid Facts(params (string Label, Control Value)[] facts)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        ThemeBinding.BindLength(grid, "space.xl", x => grid.ColumnSpacing = x);
        ThemeBinding.BindLength(grid, "space.sm", x => grid.RowSpacing = x);
        for (var i = 0; i < facts.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = ThemeVisuals.Label(facts[i].Label);
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, i);
            var value = facts[i].Value;
            value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
        }

        return grid;
    }

    /// <summary>A section heading with its count as a small figure beside it (doc 101 section 1.1: counts are not tiles).</summary>
    internal static StackPanel HeadingWithCount(string text, int count, bool small = false)
    {
        var heading = small ? ThemeVisuals.Label(text) : ThemeVisuals.Heading(text);
        var figure = ThemeVisuals.Caption(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        figure.VerticalAlignment = heading.VerticalAlignment = VerticalAlignment.Center;
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { heading, figure } };
        ThemeBinding.BindLength(line, "space.sm", x => line.Spacing = x);
        return line;
    }

    /// <summary>A notice sunk into the detail: what happened, in body text on a well.</summary>
    internal static Border Notice(string text, string name)
    {
        var body = ThemeVisuals.Body(text);
        body.Name = name;
        return ThemeVisuals.Well(body);
    }

    /// <summary>A machine value in mono at the caption size, muted: a path, a short hash, a key.</summary>
    internal static TextBlock MonoCaption(string text)
    {
        var mono = ThemeVisuals.Mono(text);
        mono.TextTrimming = TextTrimming.CharacterEllipsis;
        mono.TextWrapping = TextWrapping.NoWrap;
        ThemeBinding.BindLength(mono, "font.size.caption", x => mono.FontSize = x);
        ThemeBinding.BindBrush(mono, TextBlock.ForegroundProperty, "color.text.muted");
        return mono;
    }

    /// <summary>Running text in the danger colour, for a refusal or an error.</summary>
    internal static TextBlock Danger(string? text = null)
    {
        var block = ThemeVisuals.Body(text ?? string.Empty);
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.danger");
        return block;
    }

    /// <summary>Upper-cases the first letter only: sentence case for a word that comes from a key or an enum.</summary>
    internal static string Sentence(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // The small space between a text box's edge and the glyph inside it.
    private static Border Inset(Control child)
    {
        var inset = new Border { Child = child, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(inset, "space.sm", x => inset.Margin = new Thickness(x, 0, 0, 0));
        return inset;
    }

    // The Fluent template paints a text box from these keys in each state; the box's own resources override them for it alone.
    // Writing only a changed brush ends the resource-change loop after one round (the pattern of ThemeVisuals.Primary).
    private static void Follow(Control control, string colourToken, params string[] keys) =>
        control.GetResourceObservable("Bazaar.brush." + colourToken).Subscribe(new Watch(value =>
        {
            if (value is not IBrush brush)
            {
                return;
            }

            foreach (var key in keys)
            {
                if (!control.Resources.TryGetValue(key, out var current) || !ReferenceEquals(current, brush))
                {
                    control.Resources[key] = brush;
                }
            }
        }));

    private sealed class Watch(Action<object?> onNext) : IObserver<object?>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(object? value) => onNext(value);
    }
}

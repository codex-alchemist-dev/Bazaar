using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.Gc;

/// <summary>
/// The GC rail (doc 100 section 4, Rail; doc 101 section 1.1): the company name, a quiet search hint with its key, then one 44 px
/// <see cref="ListRow"/> per chat under the sentence-case section labels Pinned, Direct messages and Groups (each only when it has
/// rows). A row leads with the DM peer's avatar (an agent's state as a dot on its corner) or a neutral hash square for a group, shows
/// the title (semibold while unread) over a one-line "Name: text" preview, and ends with the relative time and the unread pill
/// (neutral, or the accent when it mentions you). An empty rail shows a purpose line and the key of the next action.
/// <para>
/// The keyboard drives the rail through <see cref="Selection"/> (the model's <see cref="GcRailSelection"/>), which a head registers
/// for <see cref="FocusRegion.Rail"/>; the selected row takes <c>color.state.selected</c> and the accent bar, and scrolls into view.
/// A click selects the row and opens its chat. Use it from the UI thread only.
/// </para>
/// </summary>
public sealed class GcListView : UserControl
{
    /// <summary>The key the search hint names (doc 100 section 4: the rail header's search hint).</summary>
    public const string SearchKeys = "/";

    /// <summary>The search hint's words.</summary>
    public const string SearchHint = "Search chats";

    /// <summary>The empty rail's purpose line.</summary>
    public const string EmptyPurpose = "Your chats and direct messages appear here.";

    /// <summary>The key the empty rail names: the palette (<c>client.keys.palette</c> default), where chat commands are found.</summary>
    public const string EmptyKeys = "Space Space";

    /// <summary>The next action the empty rail names.</summary>
    public const string EmptyAction = "find a chat in the command palette";

    /// <summary>The <see cref="StyledElement.Name"/> of an agent-state dot on a row's avatar.</summary>
    public const string StateDotName = "gc-rail-state";

    /// <summary>The <see cref="StyledElement.Name"/> of a row's unread pill.</summary>
    public const string PillName = "gc-rail-pill";

    // The leading avatar or group square: 32 px fits the 44 px row with its 4 px vertical padding and leaves the ring room to breathe.
    private const double _leadingSize = 32;

    // The agent-state dot, with its 2 px cut-out ring, sits on the avatar's lower right where the ring curves away.
    private const double _dotSize = 12;

    // One hand cursor for every row: a cursor wraps a platform object, so rows share it instead of making one per rebuild.
    private static readonly Cursor _hand = new(StandardCursorType.Hand);

    private static readonly TimeSpan _clockTick = TimeSpan.FromMinutes(1); // not motion: relative times are in whole minutes

    private readonly GcListViewModel _model;
    private readonly Func<DateTimeOffset> _now;
    private readonly TextBlock _heading;
    private readonly TextBlock _status;
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll;
    private readonly Control _empty;
    private readonly List<ListRow> _rows = [];
    private readonly List<(ListRow Row, GcListItemViewModel Item, TextBlock? Time)> _clocked = [];
    private readonly DispatcherTimer _clock;
    private int _shownSelected = -1;

    /// <param name="model">The list to show. Its rows, status, heading and selection are kept in step with the view.</param>
    /// <param name="now">The clock relative times are read against; the local time by default.</param>
    public GcListView(GcListViewModel model, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _now = now ?? (() => DateTimeOffset.Now);

        _heading = ThemeVisuals.Heading(model.Heading);
        _heading.TextWrapping = TextWrapping.NoWrap;
        _heading.TextTrimming = TextTrimming.CharacterEllipsis;
        _heading.VerticalAlignment = VerticalAlignment.Center;
        var headingRow = new Border { Child = _heading };
        // The heading row is as tall as the tab strip, so the rail's heading lines up with the pane tabs across the window.
        ThemeBinding.BindLength(headingRow, "layout.tabstrip.height", h => headingRow.Height = h);

        var header = new StackPanel { Children = { headingRow, Search() } };
        ThemeBinding.BindLength(header, "space.md", x => header.Margin = new Thickness(x, 0, x, x / 2));

        _status = ThemeVisuals.Muted(model.Status, small: true);
        ThemeBinding.BindLength(_status, "space.md", x => _status.Margin = new Thickness(x, 0, x, x / 2));

        _empty = ThemeVisuals.EmptyState(EmptyPurpose, EmptyKeys, EmptyAction);
        ThemeBinding.BindLength(_empty, "space.md", x => _empty.Margin = new Thickness(x, x / 2));

        _scroll = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        ThemeBinding.BindLength(_list, "space.sm", x => _list.Margin = new Thickness(0, 0, 0, x));

        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_status, Dock.Top);
        DockPanel.SetDock(_empty, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_status);
        dock.Children.Add(_empty);
        dock.Children.Add(_scroll);
        Content = dock;

        _clock = new DispatcherTimer { Interval = _clockTick };
        _clock.Tick += (_, _) => RefreshTimes();

        // Follow the model only while in a window, so a rail a head throws away does not stay subscribed; catch up on attach.
        AttachedToVisualTree += (_, _) => Follow();
        DetachedFromVisualTree += (_, _) => Unfollow();
        Rebuild();
        ShowStatus();
    }

    /// <summary>
    /// The rail's keyboard selection, for a head's region map (<see cref="RegionMap.Register"/> with <see cref="FocusRegion.Rail"/>).
    /// The same object as the model's <see cref="GcListViewModel.Selection"/>.
    /// </summary>
    public Bazaar.Client.Focus.ISelectable Selection => _model.Selection;

    /// <summary>The row views in <see cref="GcListViewModel.Rows"/> order, for tests and for the head's focus ring.</summary>
    public IReadOnlyList<ListRow> RowViews => _rows;

    /// <summary>The heading text block (the company name, or "Chats").</summary>
    public TextBlock HeadingText => _heading;

    /// <summary>
    /// The row's accessible name: the title, then the agent's state, the unread count and whether it mentions you, then the last
    /// activity in words. No middle dots; commas read as pauses.
    /// </summary>
    public static string Describe(GcListItemViewModel item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        var parts = new List<string> { item.Title };
        if (item.AgentState is { } state) parts.Add(GcRailRows.StateName(state));
        switch (GcRailRows.Pill(item))
        {
            case GcUnreadPill.Mention:
                parts.Add(GcRailRows.PillText(item) + " unread, mentions you");
                break;
            case GcUnreadPill.Plain:
                parts.Add(GcRailRows.PillText(item) + " unread");
                break;
        }

        if (item.LastActivity is { } last) parts.Add(ThemeVisuals.RelativeTime(last, now));
        return string.Join(", ", parts);
    }

    /// <summary>
    /// One rail row, built from the shared <see cref="ListRow"/>. Public so the row can be checked without a realized rail.
    /// </summary>
    /// <param name="item">The chat.</param>
    /// <param name="now">The clock its relative time is read against.</param>
    public static ListRow Row(GcListItemViewModel item, DateTimeOffset now) => Build(item, now, out _);

    /// <summary>The colour token of an agent state's dot: working healthy, waiting on you degraded, idle the muted text grey.</summary>
    public static string StateToken(GcAgentState state) => state switch
    {
        GcAgentState.Working => "color.health.healthy.background",
        GcAgentState.WaitingOnYou => "color.health.degraded.background",
        GcAgentState.Idle => "color.text.muted",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null),
    };

    private static ListRow Build(GcListItemViewModel item, DateTimeOffset now, out TextBlock? time)
    {
        ArgumentNullException.ThrowIfNull(item);
        (var trailing, time) = Trailing(item, now);
        var row = ThemeVisuals.ListRow(item.Title, GcRailRows.Preview(item), Leading(item), trailing);
        // The rows run flush to the rail's edge, where the shell draws the region's focus ring over the column (doc 100 sections 3.4 and
        // 4): the accent bar sits just inside the ring, so the selected row keeps its bar while the rail is the active region.
        ThemeBinding.BindLength(row, "focus.ring.width", width => row.BarInset = width);
        // The time sits level with the title and the pill with the preview, so the trailing column spans the row's height.
        trailing.VerticalAlignment = VerticalAlignment.Stretch;
        if (GcRailRows.Pill(item) != GcUnreadPill.None)
        {
            row.TitleText.FontWeight = FontWeight.SemiBold;
        }
        else if (row.SecondaryText is { } preview)
        {
            // A read chat's preview steps back to the muted text, so unread rows lead the eye.
            ThemeBinding.BindBrush(preview, TextBlock.ForegroundProperty, "color.text.muted");
        }

        AutomationProperties.SetName(row, Describe(item, now));
        return row;
    }

    private static Control Leading(GcListItemViewModel item)
    {
        Control face;
        if (item.IsDirectMessage)
        {
            face = item.Peer is { } peer
                ? ThemeVisuals.Avatar(peer.DisplayName, peer.HueIndex, _leadingSize, peer.IsAgent)
                : UnknownPeer();
        }
        else
        {
            face = GroupSquare();
        }

        if (item.AgentState is not { } state) return face;
        var dot = new Border
        {
            Name = StateDotName,
            Width = _dotSize,
            Height = _dotSize,
            CornerRadius = new CornerRadius(_dotSize / 2),
            BorderThickness = new Thickness(ThemeVisuals.StrokeWidth),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        ThemeBinding.BindBrush(dot, Border.BackgroundProperty, StateToken(state));
        ThemeBinding.BindBrush(dot, Border.BorderBrushProperty, "color.background.surface");
        AutomationProperties.SetName(dot, GcRailRows.StateName(state));
        return new Panel { Width = _leadingSize, Height = _leadingSize, Children = { face, dot } };
    }

    // A DM whose peer the client does not know yet: a neutral person glyph on a raised circle. A hue belongs to a person (doc 101
    // section 1.1), so a chat whose person is unknown takes none rather than one made up from the chat's id.
    private static Border UnknownPeer()
    {
        var glyph = new BazaarIcon { Kind = IconKind.User, Size = 16, IsDecorative = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(glyph, BazaarIcon.ForegroundProperty, "color.text.secondary");
        var circle = new Border { Child = glyph, Width = _leadingSize, Height = _leadingSize, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(_leadingSize / 2) };
        ThemeBinding.BindBrush(circle, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(circle, Border.BorderBrushProperty, "color.border.subtle");
        AutomationProperties.SetName(circle, "Direct message");
        return circle;
    }

    // A group: a hash glyph in the secondary text colour on a raised square with a subtle hairline. Neutral, since colour belongs to
    // people and a group is not one.
    private static Border GroupSquare()
    {
        var glyph = new BazaarIcon { Kind = IconKind.Hash, Size = 16, IsDecorative = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(glyph, BazaarIcon.ForegroundProperty, "color.text.secondary");
        var square = new Border { Child = glyph, Width = _leadingSize, Height = _leadingSize, BorderThickness = new Thickness(1) };
        ThemeBinding.BindBrush(square, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(square, Border.BorderBrushProperty, "color.border.subtle");
        ThemeBinding.BindRadius(square, "radius.sm");
        AutomationProperties.SetName(square, "Group");
        return square;
    }

    // The relative time over the unread pill, both right-aligned.
    private static (Grid Column, TextBlock? Time) Trailing(GcListItemViewModel item, DateTimeOffset now)
    {
        var column = new Grid { RowDefinitions = new RowDefinitions("*,*") };
        TextBlock? time = null;
        if (item.LastActivity is { } last)
        {
            time = ThemeVisuals.Caption(ThemeVisuals.RelativeTime(last, now));
            time.TextWrapping = TextWrapping.NoWrap;
            time.HorizontalAlignment = HorizontalAlignment.Right;
            time.VerticalAlignment = VerticalAlignment.Center;
            column.Children.Add(time);
        }

        if (GcRailRows.Pill(item) is var kind and not GcUnreadPill.None)
        {
            var pill = Pill(GcRailRows.PillText(item), kind == GcUnreadPill.Mention);
            Grid.SetRow(pill, 1);
            column.Children.Add(pill);
        }

        return (column, time);
    }

    // The unread count, fully round: the accent with on-accent text when it mentions you, else a neutral step with primary text.
    private static Border Pill(string count, bool mention)
    {
        var text = new TextBlock
        {
            Text = count,
            FontSize = ThemeVisuals.CaptionSize,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeBinding.BindLength(text, "font.size.caption", size => text.FontSize = size);
        ThemeBinding.BindBrush(text, TextBlock.ForegroundProperty, mention ? "color.text.on.accent" : "color.text.primary");
        var pill = new Border { Name = PillName, Child = text, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(pill, Border.BackgroundProperty, mention ? "color.accent.default" : "color.border.default");
        ThemeBinding.BindLength(pill, "space.xs", x => pill.Padding = new Thickness(x + (x / 2), 0));
        pill.SizeChanged += (_, e) =>
        {
            pill.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
            if (pill.MinWidth != e.NewSize.Height) pill.MinWidth = e.NewSize.Height;
        };
        AutomationProperties.SetName(pill, mention ? count + " unread, mentions you" : count + " unread");
        return pill;
    }

    // The search hint: a quiet sunken strip with the search glyph, the words and the key. It names the key; it takes no input itself.
    private static Border Search()
    {
        var glyph = new BazaarIcon { Kind = IconKind.Search, Size = 14, IsDecorative = true, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindBrush(glyph, BazaarIcon.ForegroundProperty, "color.text.muted");
        var words = ThemeVisuals.Mute(new TextBlock { Text = SearchHint, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, small: true);
        ThemeBinding.BindBrush(words, TextBlock.ForegroundProperty, "color.text.muted");
        var chip = ThemeVisuals.KeyChip(SearchKeys);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        ThemeBinding.BindLength(grid, "space.sm", x => grid.ColumnSpacing = x);
        Grid.SetColumn(words, 1);
        Grid.SetColumn(chip, 2);
        grid.Children.Add(glyph);
        grid.Children.Add(words);
        grid.Children.Add(chip);
        var strip = new Border { Child = grid };
        ThemeBinding.BindBrush(strip, Border.BackgroundProperty, "color.surface.sunken");
        ThemeBinding.BindRadius(strip, "radius.sm");
        ThemeBinding.BindLength(strip, "layout.row.height", h => strip.Height = h);
        ThemeBinding.BindLength(strip, "space.sm", x => strip.Padding = new Thickness(x, 0, x / 2, 0));
        AutomationProperties.SetName(strip, SearchHint + ", press " + SearchKeys);
        return strip;
    }

    private void Follow()
    {
        Unfollow();
        _model.RowsChanged += OnRowsChanged;
        _model.PropertyChanged += OnModelPropertyChanged;
        _model.Selection.Changed += OnSelectionChanged;
        _clock.Start();
        _heading.Text = _model.Heading;
        Rebuild();
        ShowStatus();
    }

    private void Unfollow()
    {
        _model.RowsChanged -= OnRowsChanged;
        _model.PropertyChanged -= OnModelPropertyChanged;
        _model.Selection.Changed -= OnSelectionChanged;
        _clock.Stop();
    }

    private void OnRowsChanged(object? sender, EventArgs e)
    {
        Rebuild();
        ShowStatus();
    }

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GcListViewModel.Status)) ShowStatus();
        else if (e.PropertyName == nameof(GcListViewModel.Heading)) _heading.Text = _model.Heading;
    }

    // Only a move scrolls: a refresh that keeps the same row selected leaves the scroll where the person put it.
    private void OnSelectionChanged(object? sender, EventArgs e) => ShowSelection(bringIntoView: _model.Selection.Selected != _shownSelected);

    private void Rebuild()
    {
        _list.Children.Clear();
        _rows.Clear();
        _clocked.Clear();
        var now = _now();
        var first = true;
        foreach (var section in _model.Sections)
        {
            var label = ThemeVisuals.Label(section.Label);
            label.TextWrapping = TextWrapping.NoWrap;
            var top = first;
            ThemeBinding.BindLength(label, "space.md", x => label.Margin = new Thickness(x, top ? x / 3 : x, x, x / 3));
            first = false;
            _list.Children.Add(label);
            foreach (var item in section.Items)
            {
                var row = Build(item, now, out var time);
                var index = _rows.Count;
                row.Tapped += (_, _) => Open(index);
                row.Cursor = _hand;
                if (item.LastActivity is not null) _clocked.Add((row, item, time));
                _rows.Add(row);
                _list.Children.Add(row);
            }
        }

        ShowSelection(bringIntoView: false);
    }

    // A click selects the row and opens its chat, as Enter on a selected row does.
    private void Open(int index)
    {
        var selection = _model.Selection;
        if (index >= selection.Count) return;
        selection.Select(index);
        selection.Activate();
    }

    private void ShowSelection(bool bringIntoView)
    {
        var selected = _model.Selection.Selected;
        _shownSelected = selected;
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var on = i == selected;
            ThemeVisuals.SetSelected(row, on);
            // The state dot's cut-out ring takes the fill behind it, so it reads as a notch in the avatar either way.
            if (row.GetLogicalDescendants().OfType<Border>().FirstOrDefault(b => b.Name == StateDotName) is { } dot)
            {
                ThemeBinding.BindBrush(dot, Border.BorderBrushProperty, on ? "color.state.selected" : "color.background.surface");
            }

            if (on && bringIntoView) row.BringIntoView();
        }
    }

    private void ShowStatus()
    {
        var status = _model.Status;
        var empty = string.Equals(status, GcListViewModel.StatusEmpty, StringComparison.Ordinal) && _model.Rows.Count == 0;
        _empty.IsVisible = empty;
        _status.IsVisible = !empty && status.Length > 0;
        _status.Text = status;
    }

    private void RefreshTimes()
    {
        // The caption and the row's accessible name both carry the time, so both move on.
        var now = _now();
        foreach (var (row, item, time) in _clocked)
        {
            if (time is not null && item.LastActivity is { } when) time.Text = ThemeVisuals.RelativeTime(when, now);
            AutomationProperties.SetName(row, Describe(item, now));
        }
    }
}

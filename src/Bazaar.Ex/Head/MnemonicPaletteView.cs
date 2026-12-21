using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Icons;
using Bazaar.Client.Icons.Avalonia;

namespace Bazaar.Ex.Head;

/// <summary>
/// The palette's view (doc 100 section 3.1): a query box over the filtered mnemonic list, on the overlay surface with the large radius
/// and a hairline. Each result is a 44 px row with the title on the left and, on the right, the module it comes from (mono, muted) and its
/// key sequence as a mono chip (doc 41 principle 2). A command that cannot run here keeps its row with the title muted and the words
/// "Not available" (or "Not loaded" when its module is not loaded); choosing it runs nothing, the shell says why. A command that shares
/// its mnemonic with another (doc 41 principle 6) says so in a caption under its row ("Shares the key vsearch with Search the Vault.
/// Choose which keeps it.") beside the words "Key shared"; Enter on it asks which command keeps the key. A command with no mnemonic in
/// force shows no key chip and the words "No key yet". The pick is drawn with
/// the selected state and a 2 px accent bar. Typing narrows the rows with <see cref="MnemonicPalette"/>; Up and Down move the
/// pick; Enter raises <see cref="CommandSelected"/>; Escape raises <see cref="Dismissed"/>. It holds no command logic, so the head decides
/// what a selection does. Every colour, size and family comes from theme tokens.
/// </summary>
public sealed class MnemonicPaletteView : Border
{
    /// <summary>The widest the palette grows (doc 100 section 3.1, "about 640"); wide windows add margin around it.</summary>
    public const double SheetMaxWidth = 640;

    /// <summary>
    /// The window resource the palette's background comes from when it exists: the overlay material the desktop shell publishes
    /// (<c>Bazaar.Client.Shell.ShellMaterials.OverlayBrushKey</c>). Without it the palette is on <c>color.surface.overlay</c>.
    /// </summary>
    public const string OverlayBrushKey = "Bazaar.brush.material.overlay";

    /// <summary>How many rows show before the list scrolls.</summary>
    public const int VisibleRows = 8;

    private readonly IReadOnlyList<MnemonicListRow> _rows;
    private readonly IReadOnlyList<string> _recent;
    private readonly TextBox _query = new();
    private readonly StackPanel _list = new();
    private readonly ScrollViewer _scroll = new();
    private readonly Control _empty;
    private readonly List<Row> _shownRows = [];
    private IReadOnlyList<MnemonicListRow> _shown;
    private int _selected = -1;
    private string? _echo;
    private bool _settingQuery;

    public MnemonicPaletteView(IEnumerable<MnemonicListRow> rows)
        : this(rows, [])
    {
    }

    /// <summary>A palette over <paramref name="rows"/> with the commands in <paramref name="recent"/> (most recent first) boosted.</summary>
    public MnemonicPaletteView(IEnumerable<MnemonicListRow> rows, IReadOnlyList<string> recent)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(recent);
        _rows = rows.ToList();
        _recent = recent;
        _shown = _rows;

        MaxWidth = SheetMaxWidth;
        BorderThickness = new Thickness(1);
        ClipToBounds = true;
        // The overlay material the shell publishes on the window (translucent over the window where the policy allows it, doc 93).
        this.Material(BackgroundProperty, OverlayBrushKey, "color.surface.overlay")
            .Brush(BorderBrushProperty, "color.border.default")
            .Radius("radius.lg");
        Avalonia.Automation.AutomationProperties.SetName(this, "Command palette");

        _query.PlaceholderText = "Search commands";
        _query.InnerLeftContent = new BazaarIcon { Kind = IconKind.Search, IsDecorative = true, VerticalAlignment = VerticalAlignment.Center }
            .Number(BazaarIcon.SizeProperty, "font.size.heading")
            .Brush(BazaarIcon.ForegroundProperty, "color.text.muted")
            .With((icon, v) => icon.Margin = new Thickness(v("space.md"), 0, 0, 0), "space.md");
        _query.Number(TextBox.FontSizeProperty, "font.size.heading")
            .With((box, v) => box.Margin = new Thickness(v("space.md")), "space.md");
        Avalonia.Automation.AutomationProperties.SetName(_query, "Search commands");
        _query.KeyDown += OnQueryKeyDown;
        _query.AddHandler(TextInputEvent, OnQueryTextInput, RoutingStrategies.Tunnel);
        _query.TextChanged += (_, _) =>
        {
            if (!_settingQuery)
            {
                Refresh();
            }
        };

        var separator = new Border { Height = 1 }.Brush(BackgroundProperty, "color.border.subtle");
        _scroll.Content = _list;
        _scroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        _scroll.With((s, v) => s.MaxHeight = v("layout.listrow.height") * VisibleRows, "layout.listrow.height");
        _list.With((l, v) => l.Margin = new Thickness(0, v("space.xs")), "space.xs");
        _empty = EmptyState();

        var body = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_query, Dock.Top);
        DockPanel.SetDock(separator, Dock.Top);
        body.Children.Add(_query);
        body.Children.Add(separator);
        body.Children.Add(new Panel { Children = { _scroll, _empty } });
        Child = body;

        Refresh();
    }

    /// <summary>What a screen reader says for <paramref name="row"/>: command, mnemonic, module and availability in one line.</summary>
    public static string AccessibleNameOf(MnemonicListRow row) => Row.AccessibleName(row);

    /// <summary>The words beside a row that cannot run, shares its key or has none, or null when the row needs none.</summary>
    public static string? StateTextOf(MnemonicListRow row) => Row.StateText(row);

    /// <summary>
    /// The caption under a row whose mnemonic another command shares (doc 41 principle 6), in the doc 101 voice: "Shares the key vsearch
    /// with Search the Vault. Choose which keeps it." Null for a row with no conflict.
    /// </summary>
    public static string? ConflictCaptionOf(MnemonicListRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Conflict is { } conflict
            ? $"Shares the key {WhichKey.Typable(conflict.Mnemonic)} with {Names(conflict.With)}. Choose which keeps it."
            : null;
    }

    // A state as a word plus colour (the look of ThemeVisuals.StatePill, which this project does not reference): a fully rounded outline
    // holding a dot in the state's colour and the word in primary text.
    private static Border StatePill(string word, string dotToken)
    {
        var dot = new Avalonia.Controls.Shapes.Ellipse { VerticalAlignment = VerticalAlignment.Center }
            .Brush(Avalonia.Controls.Shapes.Shape.FillProperty, dotToken)
            .Number(WidthProperty, "space.sm")
            .Number(HeightProperty, "space.sm");
        var label = new TextBlock { Text = word, VerticalAlignment = VerticalAlignment.Center }
            .Number(TextBlock.FontSizeProperty, "font.size.caption")
            .Brush(TextBlock.ForegroundProperty, "color.text.primary");
        var pill = new Border
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, label } }.Number(StackPanel.SpacingProperty, "space.xs"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        }
            .Brush(BorderBrushProperty, "color.border.default")
            .With((b, v) => b.Padding = new Thickness(v("space.sm"), v("space.xs") / 2), "space.sm", "space.xs");
        pill.SizeChanged += (_, e) => pill.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        Avalonia.Automation.AutomationProperties.SetName(pill, word);
        return pill;
    }

    // "A", "A and B", "A, B and C".
    private static string Names(IReadOnlyList<string> titles) => titles.Count switch
    {
        0 => "another command",
        1 => titles[0],
        _ => string.Join(", ", titles.Take(titles.Count - 1)) + " and " + titles[^1],
    };

    /// <summary>Moves keyboard focus to the query box, as the head does when the palette opens.</summary>
    public void FocusQuery() => _query.Focus();

    /// <summary>Raised with the command id of the row the user chose.</summary>
    public event EventHandler<string>? CommandSelected;

    /// <summary>Raised when the user dismisses the palette with Escape.</summary>
    public event EventHandler? Dismissed;

    /// <summary>The rows currently shown, in the order the list displays them.</summary>
    public IReadOnlyList<MnemonicListRow> Shown => _shown;

    /// <summary>The row Enter would choose, or null when nothing matches.</summary>
    public MnemonicListRow? Selected => _selected >= 0 && _selected < _shown.Count ? _shown[_selected] : null;

    /// <summary>The index of the picked row in <see cref="Shown"/>, or -1.</summary>
    public int SelectedIndex => _selected;

    /// <summary>The text the user has typed into the query box.</summary>
    public string Query
    {
        get => _query.Text ?? string.Empty;
        set
        {
            _settingQuery = true;
            try
            {
                _query.Text = value;
                _query.CaretIndex = value?.Length ?? 0;
            }
            finally
            {
                _settingQuery = false;
            }

            Refresh();
        }
    }

    /// <summary>
    /// Adds a character the key router consumed in palette mode. The platform may still deliver the same key as text input to the
    /// focused query box; that echo is dropped, so the character lands once.
    /// </summary>
    public void AppendTyped(char character)
    {
        _echo = character.ToString();
        Query += character;
    }

    /// <summary>Moves the selection down one row, stopping at the last.</summary>
    public void SelectNext()
    {
        if (_shown.Count > 0)
        {
            Select(Math.Min(_selected + 1, _shown.Count - 1));
        }
    }

    /// <summary>Moves the selection up one row, stopping at the first.</summary>
    public void SelectPrevious()
    {
        if (_shown.Count > 0)
        {
            Select(Math.Max(_selected - 1, 0));
        }
    }

    /// <summary>Raises <see cref="CommandSelected"/> for the selected row. Returns false when nothing is selected.</summary>
    public bool Submit()
    {
        if (Selected is not { } row)
        {
            return false;
        }

        CommandSelected?.Invoke(this, row.CommandId);
        return true;
    }

    private void Refresh()
    {
        _shown = MnemonicPalette.Filter(_rows, Query, _recent);
        _list.Children.Clear();
        _shownRows.Clear();
        for (var i = 0; i < _shown.Count; i++)
        {
            var row = new Row(this, _shown[i], i);
            _shownRows.Add(row);
            _list.Children.Add(row.View);
        }

        _empty.IsVisible = _shown.Count == 0;
        _scroll.IsVisible = _shown.Count > 0;
        _selected = -1;
        Select(_shown.Count > 0 ? 0 : -1);
    }

    private void Select(int index)
    {
        if (_selected >= 0 && _selected < _shownRows.Count)
        {
            _shownRows[_selected].SetSelected(false);
        }

        _selected = index;
        if (index >= 0 && index < _shownRows.Count)
        {
            var row = _shownRows[index];
            row.SetSelected(true);
            row.View.BringIntoView();
        }
    }

    private void OnQueryTextInput(object? sender, TextInputEventArgs e)
    {
        if (_echo is not null && e.Text == _echo)
        {
            e.Handled = true;
        }

        _echo = null;
    }

    private void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down when _shown.Count > 0:
                SelectNext();
                e.Handled = true;
                break;
            case Key.Up when _shown.Count > 0:
                SelectPrevious();
                e.Handled = true;
                break;
            case Key.Enter when Submit():
                e.Handled = true;
                break;
            case Key.Escape:
                Dismissed?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
        }
    }

    // The empty state: a purpose line and the key that acts next (doc 101 section 1.1).
    private static StackPanel EmptyState()
    {
        var text = new TextBlock { Text = "No command matches.", VerticalAlignment = VerticalAlignment.Center }
            .Number(TextBlock.FontSizeProperty, "font.size.body")
            .Brush(TextBlock.ForegroundProperty, "color.text.secondary");
        var after = new TextBlock { Text = "closes the palette", VerticalAlignment = VerticalAlignment.Center }
            .Number(TextBlock.FontSizeProperty, "font.size.body")
            .Brush(TextBlock.ForegroundProperty, "color.text.muted");
        return new StackPanel { Orientation = Orientation.Horizontal, IsVisible = false, Children = { text, KeyChip.Chip("Esc"), after } }
            .Number(StackPanel.SpacingProperty, "space.sm")
            .With((p, v) => p.Margin = new Thickness(v("space.lg"), v("space.md")), "space.lg", "space.md");
    }

    // One result row: the hover and pick fills, the accent bar (shown on the pick), the title, and the keys as a chip. Each fill keeps one
    // token binding and only its visibility changes, so a theme switch recolours a row in any state.
    private sealed class Row
    {
        private readonly Border _bar;
        private readonly Border _hover;
        private readonly Border _fill;

        public Row(MnemonicPaletteView owner, MnemonicListRow row, int index)
        {
            _bar = new Border { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left }
                .Number(WidthProperty, "focus.ring.width")
                .Brush(BackgroundProperty, "color.accent.default");
            _hover = new Border { IsVisible = false }.Brush(BackgroundProperty, "color.state.hover");
            _fill = new Border { IsVisible = false }.Brush(BackgroundProperty, "color.state.selected");
            var title = new TextBlock { Text = row.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
                .Number(TextBlock.FontSizeProperty, "font.size.body")
                .Brush(TextBlock.ForegroundProperty, row.Available ? "color.text.primary" : "color.text.muted");
            var module = new TextBlock { Text = row.Module, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
                .Family(TextBlock.FontFamilyProperty, "font.family.mono")
                .Number(TextBlock.FontSizeProperty, "font.size.caption")
                .Brush(TextBlock.ForegroundProperty, "color.text.muted");
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
            Grid.SetColumn(module, 1);
            grid.Children.Add(title);
            grid.Children.Add(module);
            if (StateText(row) is { } stateText)
            {
                // A shared key waits on the person, so it is a state pill: the word plus a dot in the degraded colour (doc 101 section 1.1).
                Control state = row.Conflict is null
                    ? new TextBlock { Text = stateText, VerticalAlignment = VerticalAlignment.Center }
                        .Number(TextBlock.FontSizeProperty, "font.size.caption")
                        .Brush(TextBlock.ForegroundProperty, "color.text.secondary")
                    : StatePill(stateText, "color.health.degraded.background");
                Grid.SetColumn(state, 2);
                grid.Children.Add(state);
            }

            if (row.Mnemonic.Length > 0)
            {
                var keys = KeyChip.Row(WhichKey.Typable(row.Mnemonic));
                keys.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(keys, 3);
                grid.Children.Add(keys);
            }

            if (ConflictCaptionOf(row) is { } captionText)
            {
                var caption = new TextBlock { Text = captionText, TextWrapping = TextWrapping.Wrap }
                    .Number(TextBlock.FontSizeProperty, "font.size.caption")
                    .Brush(TextBlock.ForegroundProperty, "color.text.secondary");
                Grid.SetRow(caption, 1);
                Grid.SetColumnSpan(caption, 4);
                grid.Children.Add(caption);
                grid.VerticalAlignment = VerticalAlignment.Center;
                grid.With((g, v) => g.RowSpacing = v("space.xs") / 2, "space.xs");
            }

            grid.With((g, v) => { g.Margin = new Thickness(v("space.lg"), 0); g.ColumnSpacing = v("space.md"); }, "space.lg", "space.md");

            // Transparent, not null, so the whole row takes the pointer. A row with a caption grows past the list row height.
            View = new Border { Background = Brushes.Transparent, Child = new Panel { Children = { _hover, _fill, grid, _bar } } }
                .Number(row.Conflict is null ? HeightProperty : MinHeightProperty, "layout.listrow.height");
            if (row.Conflict is not null)
            {
                View.With((b, v) => b.Padding = new Thickness(0, v("space.sm")), "space.sm");
            }

            Avalonia.Automation.AutomationProperties.SetName(View, AccessibleName(row));
            View.PointerEntered += (_, _) => _hover.IsVisible = true;
            View.PointerExited += (_, _) => _hover.IsVisible = false;
            View.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(View).Properties.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    owner.Select(index);
                    owner.Submit();
                }
            };
        }

        public Border View { get; }

        /// <summary>The words beside a row that cannot run, shares its key or has none; null for a row that needs none.</summary>
        public static string? StateText(MnemonicListRow row) => row switch
        {
            { Loaded: false } => "Not loaded",
            { Conflict: not null } => "Key shared",
            { Available: false } => "Not available",
            { Mnemonic.Length: 0 } => "No key yet",
            _ => null,
        };

        /// <summary>
        /// What a screen reader says for a row (doc 41 principle 7): the command and its mnemonic in one line, then its module, when it
        /// cannot run here that it is not available, and when another command shares its key the caption that says so.
        /// </summary>
        public static string AccessibleName(MnemonicListRow row)
        {
            var name = row.Mnemonic.Length > 0 ? $"{row.Title}, {WhichKey.Typable(row.Mnemonic)}, {row.Module}" : $"{row.Title}, {row.Module}";
            if (row.Conflict is { } conflict)
            {
                return name + $", shares the key {WhichKey.Typable(conflict.Mnemonic)} with {Names(conflict.With)}, choose which keeps it";
            }

            return StateText(row) is { } state ? name + ", " + state.ToLowerInvariant() : name;
        }

        public void SetSelected(bool selected)
        {
            _bar.IsVisible = selected;
            _fill.IsVisible = selected;
            View.Classes.Set("selected", selected);
        }
    }
}

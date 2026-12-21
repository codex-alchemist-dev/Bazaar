using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Bazaar.Client.Icons;
using Bazaar.Client.Motion.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;
using ISelectableHost = Bazaar.Client.Focus.ISelectableHost;

namespace Bazaar.Client.Settings;

/// <summary>
/// The settings pane body as a list plus detail (doc 100 section 4, doc 101 section 1.1). The list column holds the search box, the
/// status line and one row per section (the device's Server address block, then one per area). The detail holds every section that
/// matches the search under its heading, a row per setting: its label, a one-line description and the scope as a caption on the left,
/// the editor on the right, and a "changed" marker when the stored value is not the default. Selecting a section scrolls the detail to
/// it. The sections are rebuilt when the pane's list changes; a row updates its own error, status and buttons, so typing never loses
/// focus. Every write still goes through <see cref="SettingRowViewModel.SaveAsync"/>, so the registry's rules and audit path hold.
/// </summary>
public sealed class SettingsPaneView : Border, ISelectableHost
{
    /// <summary>Below this width the detail replaces the section list (Esc returns).</summary>
    public const double NarrowWidth = ListDetail.NarrowWidth;

    /// <summary>The style class on a row's changed-from-default marker.</summary>
    public const string ChangedMarkerClass = "changed-marker";

    // What the pane is for, the purpose line of its whole-pane state.
    private const string _purposeText = "Settings decide how the company's server and this client behave. The server checks every change and keeps a record of it.";

    // A marker dot is about half the caption size across, like the state pill's dot.
    private const double _dotShare = 0.55;

    private readonly SettingsPaneViewModel _pane;
    private readonly TextBox _search;
    private readonly TextBlock _status;
    private readonly StackPanel _sections = new() { Name = "SectionList" };
    private readonly StackPanel _detail = new();
    private readonly ListDetail _layout;
    private readonly RowSelection _selection;
    private readonly List<(string Key, ListRow Row, Control Target, Control? FirstEditor)> _entries = [];
    private string? _selectedKey;

    private SettingsPaneView(SettingsPaneViewModel pane)
    {
        _pane = pane;
        _search = PaneBlocks.SearchBox("Search settings", "Search settings");
        _search.Text = pane.Search;
        _search.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                pane.Search = _search.Text ?? string.Empty;
            }
        };

        _status = ThemeVisuals.Caption(string.Empty);
        AutomationProperties.SetName(_status, "Settings status");
        var header = new StackPanel { Children = { ThemeVisuals.Heading("Settings"), _search, _status } };
        ThemeBinding.BindLength(header, "space.sm", x => header.Spacing = x);
        ThemeBinding.BindLength(_detail, "space.xl", x => _detail.Spacing = x);
        _layout = new ListDetail(header, _sections, _detail, "Back to sections");
        _selection = new RowSelection(() => _entries.Count, SelectedIndex, Select, Activate);
        ThemeBinding.BindBrush(this, BackgroundProperty, "color.background.surface");

        pane.Changed += () =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Render();
            }
            else
            {
                Dispatcher.UIThread.Post(Render);
            }
        };

        Render();
        _ = pane.EnsureLoadedAsync();
    }

    /// <summary>
    /// The section list for the panes region (doc 100 section 3.3): <c>j</c>/<c>k</c> select a section and scroll the detail to it,
    /// <c>Enter</c> shows the detail (in the narrow layout it replaces the list) and focuses the section's first editor. The shell's
    /// panes region finds it through <see cref="ISelectableHost"/> while this pane is the shown one.
    /// </summary>
    public ISelectable Selection => _selection;

    /// <summary>True when the narrow layout shows the settings instead of the section list.</summary>
    public bool ShowsDetail => _layout.ShowsDetail;

    /// <summary>Back to the section list in the narrow layout, as Esc does inside the pane. Returns false when the list already shows.</summary>
    public bool ShowList() => _layout.ShowList();

    /// <summary>Builds the view and starts loading the pane's settings.</summary>
    public static SettingsPaneView Create(SettingsPaneViewModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        return new SettingsPaneView(pane);
    }

    /// <summary>
    /// The row label: the key after its area, words split on dots and underscores, sentence case (<c>client.hints.delay_ms</c> reads
    /// "Hints delay ms"). The key itself shows beside it in mono.
    /// </summary>
    internal static string LabelOf(SettingRowViewModel row)
    {
        var dot = row.Name.IndexOf('.', StringComparison.Ordinal);
        var rest = dot >= 0 && dot < row.Name.Length - 1 ? row.Name[(dot + 1)..] : row.Name;
        return PaneBlocks.Sentence(rest.Replace('.', ' ').Replace('_', ' '));
    }

    /// <summary>
    /// The scope as a caption in the doc's own words, sentence case: "Install scope", "Project scope" or "Agent scope" (doc 03 "Settings
    /// registry": a scope is install, project or agent). A level the server names that the docs do not is shown the same way.
    /// </summary>
    internal static string ScopeOf(SettingRowViewModel row) => PaneBlocks.Sentence(row.Definition.Scope.Name.Replace('_', ' ')) + " scope";

    private void Render()
    {
        _status.Text = _pane.StatusText;

        // Nothing at all to show (loading, not connected, an empty registry) and no device block: the whole pane says why.
        if (_pane.Rows.Count == 0 && _pane.ServerAddress is null)
        {
            _entries.Clear();
            var state = ThemeVisuals.EmptyState(_purposeText);
            var panel = new StackPanel { Children = { ThemeVisuals.Heading("Settings"), state, ThemeVisuals.Body(_pane.StatusText) } };
            ThemeBinding.BindLength(panel, "space.md", x => panel.Spacing = x);
            ThemeBinding.BindLength(panel, "space.xl", x => panel.Margin = new Thickness(x));
            Child = panel;
            _selection.Raise();
            return;
        }

        Child = _layout;
        _sections.Children.Clear();
        _detail.Children.Clear();
        _entries.Clear();
        if (_pane.ServerAddress is { } address)
        {
            var block = Bazaar.Client.ServerAddress.ServerAddressView.Create(address);
            AddSection("device:server-address", "Server address", "This device only", IconKind.Link, block, null);
        }

        foreach (var group in _pane.Groups)
        {
            var section = Section(group, out var firstEditor);
            var changed = group.Rows.Count(r => !r.IsDefault);
            var count = group.Rows.Count == 1 ? "1 setting" : $"{group.Rows.Count.ToString(CultureInfo.InvariantCulture)} settings";
            AddSection(group.Area, PaneBlocks.Sentence(group.Area), changed == 0 ? count : $"{count}, {changed.ToString(CultureInfo.InvariantCulture)} changed", IconKind.Settings, section, firstEditor);
        }

        if (_pane.Groups.Count == 0)
        {
            _detail.Children.Add(ThemeVisuals.EmptyState(_pane.StatusText));
        }

        // The selection follows its section through a search; a section the search hides is no longer selected.
        var selected = SelectedIndex();
        if (selected < 0)
        {
            _selectedKey = null;
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            _entries[i].Row.IsSelected = i == selected;
        }

        _selection.Raise();
    }

    private void AddSection(string key, string title, string secondary, IconKind icon, Control content, Control? firstEditor)
    {
        var index = _entries.Count;
        var row = ThemeVisuals.ListRow(title, secondary, PaneBlocks.Icon(icon));
        var button = PaneBlocks.RowButton(row, null, $"{title} section");
        button.Click += (_, _) =>
        {
            // The detail shows first, so the scroll to the section measures a laid-out detail in the narrow layout too.
            _layout.OpenDetail();
            Select(index);
        };
        _sections.Children.Add(button);
        _detail.Children.Add(content);
        _entries.Add((key, row, content, firstEditor));
    }

    private int SelectedIndex() => _selectedKey is null ? -1 : _entries.FindIndex(e => e.Key == _selectedKey);

    private void Select(int index)
    {
        _selectedKey = _entries[index].Key;
        for (var i = 0; i < _entries.Count; i++)
        {
            _entries[i].Row.IsSelected = i == index;
        }

        ScrollTo(index);
        _selection.Raise();
    }

    private void Activate()
    {
        var index = SelectedIndex();
        _layout.OpenDetail();
        ScrollTo(index, focus: true);
    }

    // The section's heading goes to the top of the detail, not just into view. A detail the narrow layout has just shown has no
    // positions yet, so the layout runs first.
    private void ScrollTo(int index, bool focus = false)
    {
        if (index < 0 || index >= _entries.Count)
        {
            return;
        }

        UpdateLayout();
        var (_, _, target, editor) = _entries[index];
        var scroller = _layout.DetailScroller;
        if (scroller.Content is Visual content && target.TranslatePoint(default, content) is { } at)
        {
            scroller.Offset = new Vector(scroller.Offset.X, Math.Max(0, at.Y));
        }

        if (focus)
        {
            editor?.Focus();
        }
    }

    private static StackPanel Section(SettingGroup group, out Control? firstEditor)
    {
        var panel = new StackPanel();
        var heading = ThemeVisuals.Heading(PaneBlocks.Sentence(group.Area));
        AutomationProperties.SetName(heading, $"{group.Area} settings");
        ThemeBinding.BindLength(heading, "space.sm", x => heading.Margin = new Thickness(0, 0, 0, x));
        panel.Children.Add(heading);
        firstEditor = null;
        foreach (var row in group.Rows)
        {
            panel.Children.Add(Row(row, out var editor));
            if (firstEditor is null && editor.IsEnabled && editor is not TextBlock)
            {
                firstEditor = editor;
            }
        }

        return panel;
    }

    private static Border Row(SettingRowViewModel row, out Control editor)
    {
        var label = new TextBlock { Text = LabelOf(row), FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        ThemeBinding.BindLength(label, "font.size.body", x => label.FontSize = x);
        ThemeBinding.BindBrush(label, TextBlock.ForegroundProperty, "color.text.primary");
        var marker = ChangedMarker(row);
        var title = new WrapPanel { Orientation = Orientation.Horizontal, Children = { label, marker } };
        ThemeBinding.BindLength(title, "space.sm", x => title.ItemSpacing = x);

        var key = PaneBlocks.MonoCaption(row.Name);
        var scope = ThemeVisuals.Caption(ScopeOf(row));
        var who = ThemeVisuals.Caption(row.WhoMayChangeText);
        var defaultValue = ThemeVisuals.Caption("Default " + row.DefaultText);
        var saved = ThemeVisuals.Caption("Saved value " + row.CurrentText);
        key.VerticalAlignment = scope.VerticalAlignment = who.VerticalAlignment = defaultValue.VerticalAlignment = saved.VerticalAlignment = VerticalAlignment.Center;
        var meta = new WrapPanel { Orientation = Orientation.Horizontal, Children = { key, scope, who, defaultValue, saved } };
        ThemeBinding.BindLength(meta, "space.md", x => meta.ItemSpacing = x);

        var text = new StackPanel { Children = { title, ThemeVisuals.Muted(row.Description, small: true), meta } };
        ThemeBinding.BindLength(text, "space.xs", x => text.Spacing = x);
        if (row.ApprovalText is { } approval)
        {
            text.Children.Add(ThemeVisuals.Caption(approval));
        }

        if (row.ReadOnlyReason is { } readOnly)
        {
            text.Children.Add(ThemeVisuals.Caption(readOnly));
        }

        var error = PaneBlocks.Danger();
        error.IsVisible = false;
        error.Classes.Add("error");
        var note = ThemeVisuals.Muted(string.Empty, small: true);
        note.IsVisible = false;
        text.Children.Add(error);
        text.Children.Add(note);

        var save = ThemeVisuals.Secondary(new Button { Content = "Save", IsEnabled = false });
        AutomationProperties.SetName(save, $"Save {row.Name}");
        var revert = ThemeVisuals.Secondary(new Button { Content = "Revert", IsEnabled = false });
        revert.Classes.Add("subtle");
        AutomationProperties.SetName(revert, $"Revert {row.Name}");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { revert, save } };
        ThemeBinding.BindLength(buttons, "space.sm", x => buttons.Spacing = x);

        var edit = Editor(row);
        AutomationProperties.SetName(edit, $"{row.Name} value");
        edit.IsEnabled = row.CanEdit;
        edit.HorizontalAlignment = HorizontalAlignment.Right;
        editor = edit;
        var control = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Children = { edit, buttons } };
        ThemeBinding.BindLength(control, "space.sm", x => control.Spacing = x);
        Grid.SetColumn(control, 1);

        void Sync()
        {
            error.Text = row.Error;
            error.IsVisible = row.Error is not null;
            var status = row.Status ?? row.PendingNote;
            note.Text = status;
            note.IsVisible = status is not null;
            save.IsEnabled = row.CanSave;
            revert.IsEnabled = row.CanEdit && row.IsDirty;
            buttons.IsVisible = row.CanEdit && row.IsDirty;
            marker.IsVisible = defaultValue.IsVisible = !row.IsDefault;

            // While the editor holds an unsaved draft (or one held for approval), the value in force shows beside it.
            saved.Text = "Saved value " + row.CurrentText;
            saved.IsVisible = row.IsDirty;
        }

        row.Changed += () =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Sync();
            }
            else
            {
                Dispatcher.UIThread.Post(Sync);
            }
        };
        save.Click += async (_, _) => await row.SaveAsync().ConfigureAwait(true);
        revert.Click += (_, _) =>
        {
            row.Revert();
            Reset(edit, row);
        };
        Sync();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { text, control } };
        ThemeBinding.BindLength(grid, "space.xl", x => grid.ColumnSpacing = x);
        var line = new Border { Child = grid, BorderThickness = new Thickness(0, 1, 0, 0) };
        ThemeBinding.BindBrush(line, BorderBrushProperty, "color.border.subtle");
        ThemeBinding.BindLength(line, "space.md", x => line.Padding = new Thickness(0, x));
        AutomationProperties.SetName(line, row.Name);
        return line;
    }

    // "changed" on the accent-subtle fill with an accent dot: the stored value is not the default. The word carries the meaning, the
    // accessible name says it in full.
    private static Border ChangedMarker(SettingRowViewModel row)
    {
        var dot = new Ellipse { VerticalAlignment = VerticalAlignment.Center, Width = ThemeVisuals.CaptionSize * _dotShare, Height = ThemeVisuals.CaptionSize * _dotShare };
        ThemeBinding.BindBrush(dot, Shape.FillProperty, "color.accent.default");
        ThemeBinding.BindLength(dot, "font.size.caption", x => dot.Width = dot.Height = x * _dotShare);
        var word = new TextBlock { Text = "changed", VerticalAlignment = VerticalAlignment.Center, FontSize = ThemeVisuals.CaptionSize };
        ThemeBinding.BindLength(word, "font.size.caption", x => word.FontSize = x);
        ThemeBinding.BindBrush(word, TextBlock.ForegroundProperty, "color.text.primary");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, word } };
        ThemeBinding.BindLength(content, "space.xs", x => content.Spacing = x);
        var marker = new Border { Child = content, VerticalAlignment = VerticalAlignment.Center };
        marker.Classes.Add(ChangedMarkerClass);
        ThemeBinding.BindBrush(marker, BackgroundProperty, "color.accent.subtle");
        ThemeBinding.BindLength(marker, "space.sm", x => marker.Padding = new Thickness(x * 3 / 4, x / 4));
        marker.SizeChanged += (_, e) => marker.CornerRadius = new CornerRadius(e.NewSize.Height / 2);
        AutomationProperties.SetName(marker, $"Changed from the default, {row.DefaultText}");
        return marker;
    }

    private static Control Editor(SettingRowViewModel row)
    {
        switch (row.EditorKind)
        {
            case SettingEditorKind.Toggle:
                var toggle = new ToggleSwitch { IsChecked = string.Equals(row.Draft, "true", StringComparison.OrdinalIgnoreCase), OnContent = "On", OffContent = "Off" };
                toggle.IsCheckedChanged += (_, _) => row.Draft = toggle.IsChecked == true ? "true" : "false";
                return toggle;
            case SettingEditorKind.Choice:
                // The draft keeps the wire name (snake_case); the list shows it in words ("built_in" reads "Built in").
                var combo = new ComboBox
                {
                    ItemsSource = row.Choices,
                    SelectedItem = row.Draft,
                    ItemTemplate = new FuncDataTemplate<string>((choice, _) => new TextBlock { Text = ChoiceText(choice) }),
                };
                Wide(combo);
                combo.SelectionChanged += (_, _) => row.Draft = combo.SelectedItem as string ?? string.Empty;
                return combo;
            case SettingEditorKind.ReadOnlyValue:
                var value = PaneBlocks.MonoCaption(row.CurrentText);
                value.TextWrapping = TextWrapping.Wrap;
                return value;
            default:
                var box = PaneBlocks.Sink(ThemeVisuals.Input(new TextBox { Text = row.Draft }));
                Wide(box);
                box.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TextBox.TextProperty)
                    {
                        row.Draft = box.Text ?? string.Empty;
                    }
                };
                return box;
        }
    }

    /// <summary>A choice's wire name in words, sentence case: <c>cloudflare_routing</c> reads "Cloudflare routing".</summary>
    internal static string ChoiceText(string? choice) => PaneBlocks.Sentence((choice ?? string.Empty).Replace('_', ' '));

    // Text and choice editors share one width, so their right edges and left edges line up down the section.
    private static void Wide(Control editor) =>
        ThemeBinding.BindLength(editor, "layout.sidebar.width.expanded", x => editor.Width = x);

    private static void Reset(Control editor, SettingRowViewModel row)
    {
        switch (editor)
        {
            case ToggleSwitch toggle:
                toggle.IsChecked = string.Equals(row.Draft, "true", StringComparison.OrdinalIgnoreCase);
                break;
            case ComboBox combo:
                combo.SelectedItem = row.Draft;
                break;
            case TextBox box:
                box.Text = row.Draft;
                break;
        }
    }
}

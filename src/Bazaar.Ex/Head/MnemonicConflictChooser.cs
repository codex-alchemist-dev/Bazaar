using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Ex.Head;

/// <summary>
/// The choose step of a mnemonic conflict (doc 41 principle 6, DECIDED: "the user chooses which one keeps the mnemonic"): a sheet that
/// names the shared key and lists the commands that share it, the one that has it now first. Up and Down (or j and k) move the pick, Enter
/// raises <see cref="Chosen"/> with the command that keeps the key, Esc raises <see cref="Cancelled"/>. It works by keyboard alone; a
/// pointer press on a row chooses it too. The sheet stores nothing: the head saves the choice as a remap. It looks like the palette: the
/// overlay surface, the large radius, a hairline, 44 px rows with the selected fill and the accent bar, and every value from theme tokens.
/// </summary>
public sealed class MnemonicConflictChooser : Border
{
    private readonly List<Row> _rows = [];
    private int _selected = -1;

    public MnemonicConflictChooser(MnemonicConflictRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Parties.Count < 2)
        {
            throw new ArgumentException("A conflict needs at least two commands.", nameof(request));
        }

        Request = request;
        MaxWidth = MnemonicPaletteView.SheetMaxWidth;
        BorderThickness = new Thickness(1);
        ClipToBounds = true;
        Focusable = true;
        this.Material(BackgroundProperty, MnemonicPaletteView.OverlayBrushKey, "color.surface.overlay")
            .Brush(BorderBrushProperty, "color.border.default")
            .Radius("radius.lg");
        Avalonia.Automation.AutomationProperties.SetName(this, Heading);

        var heading = new StackPanel { Orientation = Orientation.Horizontal, Children = { Text("Choose which command keeps", "font.size.heading", "color.text.primary"), KeyChip.Chip(SharedKey) } }
            .Number(StackPanel.SpacingProperty, "space.sm");
        var purpose = Text(
            request.Parties.Count == 2
                ? "Both commands have this key. The one you choose keeps it, and you can give the other a new key next."
                : $"{request.Parties.Count} commands have this key. The one you choose keeps it, and you can give the others new keys next.",
            "font.size.body",
            "color.text.secondary");
        purpose.TextWrapping = TextWrapping.Wrap;
        var top = new StackPanel { Children = { heading, purpose } }
            .Number(StackPanel.SpacingProperty, "space.xs")
            .With((p, v) => p.Margin = new Thickness(v("space.lg"), v("space.md")), "space.lg", "space.md");

        var list = new StackPanel().With((l, v) => l.Margin = new Thickness(0, v("space.xs")), "space.xs");
        for (var i = 0; i < request.Parties.Count; i++)
        {
            var row = new Row(this, request.Parties[i], i, request.Parties[i].CommandId == request.HolderId);
            _rows.Add(row);
            list.Children.Add(row.View);
        }

        var hints = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                KeyChip.Row("Up  Down"), Text("move", "font.size.label", "color.text.muted"),
                KeyChip.Chip("Enter"), Text("keeps it", "font.size.label", "color.text.muted"),
                KeyChip.Chip("Esc"), Text("decide later", "font.size.label", "color.text.muted"),
            },
        }
            .Number(StackPanel.SpacingProperty, "space.sm")
            .With((p, v) => p.Margin = new Thickness(v("space.lg"), v("space.md")), "space.lg", "space.md");

        var separator = new Border { Height = 1 }.Brush(BackgroundProperty, "color.border.subtle");
        var footerSeparator = new Border { Height = 1 }.Brush(BackgroundProperty, "color.border.subtle");
        Child = new StackPanel { Children = { top, separator, list, footerSeparator, hints } };

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Select(0);
    }

    /// <summary>Raised with the id of the command the person chose to keep the key.</summary>
    public event EventHandler<string>? Chosen;

    /// <summary>Raised when the person leaves with Esc; the holder keeps the key and the conflict stays in the palette.</summary>
    public event EventHandler? Cancelled;

    /// <summary>The conflict this sheet settles.</summary>
    public MnemonicConflictRequest Request { get; }

    /// <summary>The shared key as the person types it.</summary>
    public string SharedKey => WhichKey.Typable(Request.Mnemonic);

    /// <summary>The sheet's heading and accessible name.</summary>
    public string Heading => $"Choose which command keeps {SharedKey}";

    /// <summary>The command Enter would choose.</summary>
    public string SelectedCommandId => Request.Parties[_selected].CommandId;

    /// <summary>The index of the picked row.</summary>
    public int SelectedIndex => _selected;

    /// <summary>What a screen reader says for a choice: the command, its module and, for the holder, that it has the key now.</summary>
    public static string AccessibleNameOf(MnemonicListRow party, bool holds) =>
        $"{party.Title}, {party.Module}" + (holds ? ", has the key now" : string.Empty);

    /// <summary>Moves keyboard focus to the sheet, as the head does when it opens.</summary>
    public void FocusSheet() => Focus();

    /// <summary>Moves the pick down one row, stopping at the last.</summary>
    public void SelectNext() => Select(Math.Min(_selected + 1, _rows.Count - 1));

    /// <summary>Moves the pick up one row, stopping at the first.</summary>
    public void SelectPrevious() => Select(Math.Max(_selected - 1, 0));

    /// <summary>Raises <see cref="Chosen"/> for the picked row.</summary>
    public void Submit() => Chosen?.Invoke(this, SelectedCommandId);

    private void Select(int index)
    {
        if (_selected >= 0)
        {
            _rows[_selected].SetSelected(false);
        }

        _selected = index;
        _rows[index].SetSelected(true);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is not KeyModifiers.None and not KeyModifiers.Shift)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Down or Key.J:
                SelectNext();
                break;
            case Key.Up or Key.K:
                SelectPrevious();
                break;
            case Key.Enter:
                Submit();
                break;
            case Key.Escape:
                Cancelled?.Invoke(this, EventArgs.Empty);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private static TextBlock Text(string text, string size, string colour) =>
        new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }
            .Number(TextBlock.FontSizeProperty, size)
            .Brush(TextBlock.ForegroundProperty, colour);

    // One choice: the title, the module (mono, muted), and for the holder the words "Has the key now".
    private sealed class Row
    {
        private readonly Border _bar;
        private readonly Border _fill;

        public Row(MnemonicConflictChooser owner, MnemonicListRow party, int index, bool holds)
        {
            _bar = new Border { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left }
                .Number(WidthProperty, "focus.ring.width")
                .Brush(BackgroundProperty, "color.accent.default");
            _fill = new Border { IsVisible = false }.Brush(BackgroundProperty, "color.state.selected");
            var title = Text(party.Title, "font.size.body", "color.text.primary");
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var module = new TextBlock { Text = party.Module, VerticalAlignment = VerticalAlignment.Center }
                .Family(TextBlock.FontFamilyProperty, "font.family.mono")
                .Number(TextBlock.FontSizeProperty, "font.size.caption")
                .Brush(TextBlock.ForegroundProperty, "color.text.muted");
            // For the holder the words "Has the key now", then the module, sit together on the right, so the module lines up in every row.
            var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { module } }.Number(StackPanel.SpacingProperty, "space.md");
            if (holds)
            {
                right.Children.Insert(0, Text("Has the key now", "font.size.caption", "color.text.secondary"));
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(right, 1);
            grid.Children.Add(title);
            grid.Children.Add(right);
            grid.With((g, v) => { g.Margin = new Thickness(v("space.lg"), 0); g.ColumnSpacing = v("space.md"); }, "space.lg", "space.md");
            View = new Border { Background = Brushes.Transparent, Child = new Panel { Children = { _fill, grid, _bar } } }
                .Number(HeightProperty, "layout.listrow.height");
            Avalonia.Automation.AutomationProperties.SetName(View, AccessibleNameOf(party, holds));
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

        public void SetSelected(bool selected)
        {
            _bar.IsVisible = selected;
            _fill.IsVisible = selected;
            View.Classes.Set("selected", selected);
        }
    }
}

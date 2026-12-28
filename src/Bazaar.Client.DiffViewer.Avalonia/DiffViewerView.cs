using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.DiffViewer;

/// <summary>
/// The shared diff component (docs/design/76 section 7): renders <see cref="DiffRow"/>s as bordered rows, one column per cell with its label
/// above the value, then the row's action buttons. Colours come from theme tokens only and every state is also a word. Keyboard: every action
/// is a button in tab order. It makes no decision: pressing a button calls the row's callback.
/// </summary>
public static class DiffViewerView
{
    /// <summary>Builds the view for <paramref name="rows"/>.</summary>
    public static StackPanel Create(IReadOnlyList<DiffRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var list = Spaced(new StackPanel { Name = "DiffViewer" }, "space.sm");
        foreach (var row in rows)
        {
            list.Children.Add(Row(row));
        }

        return list;
    }

    private static Border Row(DiffRow row)
    {
        var body = Spaced(new StackPanel(), "space.sm");
        var head = Spaced(new StackPanel { Orientation = Orientation.Horizontal }, "space.md");
        head.Children.Add(new TextBlock { Text = row.Field, FontWeight = FontWeight.SemiBold, Name = "DiffField" });
        if (row.Marker is { } marker)
        {
            head.Children.Add(Colour(new TextBlock { Text = marker, Name = "DiffMarker" }, "color.text.danger"));
        }

        body.Children.Add(head);

        var cells = new Grid { Name = $"DiffCells_{row.Id}" };
        for (var i = 0; i < row.Cells.Count; i++)
        {
            cells.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var cell = row.Cells[i];
            var column = Spaced(new StackPanel { Name = $"Column_{row.Id}_{cell.Label}" }, "space.xs");
            ThemeBinding.BindLength(column, "space.md", space => column.Margin = new Thickness(0, 0, space, 0));
            var label = Colour(new TextBlock { Text = cell.Label, Name = "ColumnLabel" }, "color.text.secondary");
            ThemeBinding.BindLength(label, "font.size.label", size => label.FontSize = size);
            column.Children.Add(label);
            var value = new TextBlock { Text = cell.Display, TextWrapping = TextWrapping.Wrap, Name = $"Cell_{row.Id}_{cell.Label}" };
            AutomationProperties.SetName(value, $"{row.Field}, {cell.Label.ToLowerInvariant()}: {cell.Display}");
            column.Children.Add(value);
            Grid.SetColumn(column, i);
            cells.Children.Add(column);
        }

        body.Children.Add(cells);

        if (row.Actions.Count > 0 || row.Manual is not null)
        {
            var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var action in row.Actions)
            {
                var button = Trailing(new Button { Content = action.Label, Name = $"{action.Id}_{row.Id}" });
                AutomationProperties.SetName(button, $"{action.Label}: {row.Field}");
                var run = action.Run;
                button.Click += async (_, _) => await run();
                buttons.Children.Add(button);
            }

            if (row.Manual is { } manual)
            {
                var entry = Trailing(new TextBox { Name = $"Manual_{row.Id}", MinWidth = 200, PlaceholderText = manual.Label });
                AutomationProperties.SetName(entry, $"{manual.Label}: {row.Field}");
                var apply = Trailing(new Button { Content = "Use this value", Name = $"UseManual_{row.Id}" });
                AutomationProperties.SetName(apply, $"Use the typed value: {row.Field}");
                apply.Click += async (_, _) => await manual.Apply(entry.Text ?? string.Empty);
                buttons.Children.Add(entry);
                buttons.Children.Add(apply);
            }

            body.Children.Add(buttons);
        }

        // A raised card: the raised surface, a hairline, the card radius and the medium padding.
        var border = new Border { Name = $"DiffRow_{row.Id}", BorderThickness = new Thickness(1), Child = body };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.raised");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.default");
        ThemeBinding.BindRadius(border, "radius.md");
        ThemeBinding.BindPadding(border, "space.md", "space.md");
        AutomationProperties.SetName(border, row.AccessibleName);
        return border;
    }

    private static TextBlock Colour(TextBlock block, string token)
    {
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, token);
        return block;
    }

    private static StackPanel Spaced(StackPanel panel, string token)
    {
        ThemeBinding.BindLength(panel, token, space => panel.Spacing = space);
        return panel;
    }

    private static T Trailing<T>(T control)
        where T : Control
    {
        ThemeBinding.BindLength(control, "space.sm", space => control.Margin = new Thickness(0, 0, space, 0));
        return control;
    }
}

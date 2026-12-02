using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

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
        var list = new StackPanel { Spacing = 6, Name = "DiffViewer" };
        foreach (var row in rows)
        {
            list.Children.Add(Row(row));
        }

        return list;
    }

    private static Border Row(DiffRow row)
    {
        var body = new StackPanel { Spacing = 4 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        head.Children.Add(new TextBlock { Text = row.Field, FontWeight = FontWeight.SemiBold, Name = "DiffField" });
        if (row.Marker is { } marker)
        {
            head.Children.Add(new TextBlock { Text = marker, Foreground = Brush("Bazaar.brush.color.text.danger", "Bazaar.brush.color.text.secondary"), Name = "DiffMarker" });
        }

        body.Children.Add(head);

        var cells = new Grid { Name = $"DiffCells_{row.Id}" };
        for (var i = 0; i < row.Cells.Count; i++)
        {
            cells.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var cell = row.Cells[i];
            var column = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 0), Name = $"Column_{row.Id}_{cell.Label}" };
            column.Children.Add(new TextBlock { Text = cell.Label, Foreground = Brush("Bazaar.brush.color.text.secondary"), Name = "ColumnLabel" });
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
                var button = new Button { Content = action.Label, Name = $"{action.Id}_{row.Id}", Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(button, $"{action.Label}: {row.Field}");
                var run = action.Run;
                button.Click += async (_, _) => await run();
                buttons.Children.Add(button);
            }

            if (row.Manual is { } manual)
            {
                var entry = new TextBox { Name = $"Manual_{row.Id}", MinWidth = 200, PlaceholderText = manual.Label };
                AutomationProperties.SetName(entry, $"{manual.Label}: {row.Field}");
                var apply = new Button { Content = "Use this value", Name = $"UseManual_{row.Id}", Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(apply, $"Use the typed value: {row.Field}");
                apply.Click += async (_, _) => await manual.Apply(entry.Text ?? string.Empty);
                buttons.Children.Add(entry);
                buttons.Children.Add(apply);
            }

            body.Children.Add(buttons);
        }

        var border = new Border
        {
            Name = $"DiffRow_{row.Id}",
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("Bazaar.brush.color.border.default"),
            CornerRadius = new CornerRadius(6),
            Child = body,
        };
        AutomationProperties.SetName(border, row.AccessibleName);
        return border;
    }

    private static IBrush Brush(params string[] keys)
    {
        var app = Application.Current;
        if (app is null)
        {
            return Brushes.Transparent;
        }

        foreach (var key in keys)
        {
            if (app.TryGetResource(key, app.ActualThemeVariant, out var value) && value is IBrush brush)
            {
                return brush;
            }
        }

        return Brushes.Transparent;
    }
}

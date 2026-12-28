using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Bazaar.Client.Motion.Avalonia;

namespace Bazaar.Client.GitGui.Diff;

/// <summary>
/// The native text diff: a header, any notice, and a virtualised list of rows with old and new line numbers, a +/- marker and
/// the text. Colours, the mono family and spacing come from the theme tokens; added and removed lines use the health pairs. It draws on every head, including Android, and needs no editor component.
/// </summary>
public sealed class NativeDiffSurface : IDiffSurface
{
    private const double _numberWidth = 48;
    private const double _markerWidth = 20;

    public DiffSurfaceKind Kind => DiffSurfaceKind.Native;

    object IDiffSurface.Create(DiffModel model) => CreateControl(model);

    /// <summary>Builds the native diff control for one file.</summary>
    public static Control CreateControl(DiffModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var root = new DockPanel();

        var header = GitVisuals.Spaced(new StackPanel(), "space.xs");
        ThemeBinding.BindLength(header, "space.sm", space => header.Margin = new Thickness(0, 0, 0, space));
        var title = model.OldPath is { Length: > 0 } old && old != model.Path ? $"{old} → {model.Path}" : model.Path;
        header.Children.Add(GitVisuals.Mono(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }));
        header.Children.Add(Themed(new TextBlock { Text = Summary(model), TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary));
        if (model.Truncated)
        {
            header.Children.Add(Notice("This file's diff was cut at the server size limit. Open it on the provider's site to see the rest."));
        }

        if (NoticeText(model) is { } notice)
        {
            header.Children.Add(Notice(notice));
        }

        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // A ListBox virtualises its rows, so a patch with thousands of lines builds only the visible ones.
        var list = new ListBox
        {
            ItemsSource = model.Rows(),
            ItemTemplate = new FuncDataTemplate<DiffLine>((line, _) => line is null ? null : Row(line)),
            Focusable = false,
        };

        // Rows sit flush, one text line each, so a run of changed lines reads as one bar down the marker column.
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, default(Thickness)),
                new Setter(Layoutable.MinHeightProperty, 0d),
            },
        });
        AutomationProperties.SetName(list, $"Diff of {model.Path}");
        root.Children.Add(list);
        return root;
    }

    private static string? NoticeText(DiffModel model) => model.Notice switch
    {
        DiffNotice.Binary => "Binary file; there is no text diff.",
        DiffNotice.NoPatch when string.Equals(model.Status, "renamed", StringComparison.OrdinalIgnoreCase) => "Renamed with no content changes.",
        DiffNotice.NoPatch => "No patch to show for this file.",
        _ => null,
    };

    private static TextBlock Notice(string text) => Themed(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, GitVisuals.TextSecondary);

    // "Modified, 2 lines added, 1 removed": the status and the counts as a sentence, not a meta string.
    private static string Summary(DiffModel model)
    {
        var status = model.Status.Length > 0 ? char.ToUpperInvariant(model.Status[0]) + model.Status[1..] : "Changed";
        var added = model.Additions == 1 ? "1 line added" : $"{model.Additions.ToString(CultureInfo.InvariantCulture)} lines added";
        return $"{status}, {added}, {model.Deletions.ToString(CultureInfo.InvariantCulture)} removed";
    }

    private static Grid Row(DiffLine line)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{_numberWidth},{_numberWidth},{_markerWidth},*") };

        string marker;
        string? fill = null;
        string? mark = null;
        string? text = null;
        switch (line.Kind)
        {
            case DiffLineKind.Added:
                marker = "+";
                fill = GitVisuals.AddedFill;
                mark = GitVisuals.AddedMark;
                break;
            case DiffLineKind.Removed:
                marker = "-";
                fill = GitVisuals.RemovedFill;
                mark = GitVisuals.RemovedMark;
                break;
            case DiffLineKind.HunkHeader:
            case DiffLineKind.Collapsed:
            case DiffLineKind.NoNewline:
                marker = string.Empty;
                text = GitVisuals.TextMuted;
                break;
            default:
                marker = " ";
                break;
        }

        AddCell(grid, 0, line.OldNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, GitVisuals.TextMuted, HorizontalAlignment.Right);
        AddCell(grid, 1, line.NewNumber?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, GitVisuals.TextMuted, HorizontalAlignment.Right);
        var markerCell = AddCell(grid, 2, marker, mark, HorizontalAlignment.Center);
        if (fill is not null)
        {
            // The marker cell carries the pair's background; the text itself stays in the reading colour.
            grid.Children.Remove(markerCell);
            var swatch = new Border { Name = "DiffMarker", Child = markerCell };
            ThemeBinding.BindBrush(swatch, Border.BackgroundProperty, fill);
            Grid.SetColumn(swatch, 2);
            grid.Children.Add(swatch);
        }

        var body = AddCell(grid, 3, line.Text, text, HorizontalAlignment.Left);
        ThemeBinding.BindLength(body, "space.sm", space => body.Margin = new Thickness(space, 0, 0, 0));
        AutomationProperties.SetName(grid, line.Kind switch
        {
            DiffLineKind.Added => $"added: {line.Text}",
            DiffLineKind.Removed => $"removed: {line.Text}",
            _ => line.Text,
        });
        return grid;
    }

    private static TextBlock AddCell(Grid grid, int column, string text, string? brushToken, HorizontalAlignment alignment)
    {
        var cell = GitVisuals.Mono(new TextBlock { Text = text, HorizontalAlignment = alignment });
        if (column >= 2)
        {
            // The number columns keep their whole fixed width for digits; only the marker and the text take padding.
            ThemeBinding.BindLength(cell, "space.xs", space => cell.Padding = new Thickness(space, 0));
        }
        if (brushToken is not null)
        {
            Themed(cell, brushToken);
        }

        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
        return cell;
    }

    private static TextBlock Themed(TextBlock block, string token) => GitVisuals.Themed(block, token);
}

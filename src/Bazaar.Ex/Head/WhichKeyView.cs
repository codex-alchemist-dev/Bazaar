using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Ex.Head;

/// <summary>
/// The which-key list (doc 100 section 3.2) as a raised strip above the status bar: the overlay surface with a hairline and the card
/// radius, a title, then each group as a wrap of fixed-width cells, each a key chip and its label. It only shows; it never runs anything.
/// </summary>
public sealed class WhichKeyView : Border
{
    public WhichKeyView(WhichKeySheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        Sheet = sheet;
        BorderThickness = new Thickness(1);
        ClipToBounds = true;
        this.Brush(BackgroundProperty, "color.surface.overlay")
            .Brush(BorderBrushProperty, "color.border.default")
            .Radius("radius.md")
            .With((b, v) => b.Padding = new Thickness(v("space.lg"), v("space.md")), "space.lg", "space.md");
        Avalonia.Automation.AutomationProperties.SetName(this, sheet.Title);

        var body = new StackPanel().Number(StackPanel.SpacingProperty, "space.sm");
        body.Children.Add(new TextBlock { Text = sheet.Title }
            .Family(TextBlock.FontFamilyProperty, "font.family.heading")
            .Number(TextBlock.FontSizeProperty, "font.size.heading")
            .Brush(TextBlock.ForegroundProperty, "color.text.primary"));

        foreach (var section in sheet.Sections)
        {
            var group = new StackPanel().Number(StackPanel.SpacingProperty, "space.xs");
            if (section.Heading.Length > 0)
            {
                group.Children.Add(new TextBlock { Text = section.Heading }
                    .Number(TextBlock.FontSizeProperty, "font.size.label")
                    .Brush(TextBlock.ForegroundProperty, "color.text.muted"));
            }

            var cells = new WrapPanel { Orientation = Orientation.Horizontal }
                .Number(WrapPanel.ItemWidthProperty, "layout.sidebar.width.expanded")
                .Number(WrapPanel.ItemHeightProperty, "layout.row.height");
            foreach (var entry in section.Entries)
            {
                cells.Children.Add(Cell(entry));
            }

            group.Children.Add(cells);
            body.Children.Add(group);
        }

        Child = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    /// <summary>The list this view shows.</summary>
    public WhichKeySheet Sheet { get; }

    // The chip keeps its width; the label takes the rest of the cell and trims rather than run into the next cell.
    private static DockPanel Cell(WhichKeyEntry entry)
    {
        var label = new TextBlock { Text = entry.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
            .Number(TextBlock.FontSizeProperty, "font.size.body")
            .Brush(TextBlock.ForegroundProperty, "color.text.secondary")
            .With((t, v) => t.Margin = new Thickness(v("space.sm"), 0, v("space.md"), 0), "space.sm", "space.md");
        var chip = KeyChip.Row(entry.Keys);
        DockPanel.SetDock(chip, Dock.Left);
        var cell = new DockPanel { LastChildFill = true, Children = { chip, label } };
        Avalonia.Automation.AutomationProperties.SetName(cell, entry.Keys + ", " + entry.Label);
        return cell;
    }
}

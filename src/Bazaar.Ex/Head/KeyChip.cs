using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Bazaar.Ex.Head;

/// <summary>
/// A key sequence drawn as a small chip: mono text (doc 101 section 1.1, machine values in mono only) on the sunken surface, a subtle
/// hairline and the control radius. Several keys separated by two spaces (<c>"gg  G"</c>) become a row of chips.
/// </summary>
internal static class KeyChip
{
    /// <summary>The separator between keys that get their own chip in one entry.</summary>
    public const string Separator = "  ";

    /// <summary>One chip per key in <paramref name="keys"/>, in a row with a small gap.</summary>
    public static Control Row(string keys)
    {
        var parts = keys.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            return Chip(parts[0]);
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }
            .Number(StackPanel.SpacingProperty, "space.xs");
        foreach (var part in parts)
        {
            row.Children.Add(Chip(part));
        }

        return row;
    }

    /// <summary>One chip with <paramref name="keys"/> in it.</summary>
    public static Border Chip(string keys)
    {
        var text = new TextBlock { Text = keys, VerticalAlignment = VerticalAlignment.Center }
            .Family(TextBlock.FontFamilyProperty, "font.family.mono")
            .Number(TextBlock.FontSizeProperty, "font.size.label")
            .Brush(TextBlock.ForegroundProperty, "color.text.primary");
        var chip = new Border
        {
            Child = text,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        }
            .Brush(Border.BackgroundProperty, "color.surface.sunken")
            .Brush(Border.BorderBrushProperty, "color.border.subtle")
            .Radius("radius.sm")
            .With((b, v) => b.Padding = new Thickness(v("space.sm"), v("space.xs") / 2), "space.sm", "space.xs");
        Avalonia.Automation.AutomationProperties.SetName(chip, keys);
        return chip;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Bazaar.Client.Icons.Avalonia.Tests;

/// <summary>
/// Renders the whole icon set as a labelled sheet, on a dark and on a light ground, so a person can judge weight, legibility and
/// consistency. Each cell shows the icon at 48 (to read the geometry), 24, 16 and 14 pixels. With <c>BAZAAR_SCREENSHOT_DIR</c> set the
/// sheets are saved as PNGs; either way a sheet that renders blank fails.
/// </summary>
public class IconSheetTests
{
    private const string _directoryVariable = "BAZAAR_SCREENSHOT_DIR";
    private static readonly double[] _sizes = [48, 24, 16, 14];

    [AvaloniaTheory]
    [InlineData("icons-dark", "#000000", "#F3F5F9")]
    [InlineData("icons-light", "#F4F1EA", "#1B1F27")]
    public void Icon_sheet_renders_every_icon(string name, string ground, string ink)
    {
        var foreground = new SolidColorBrush(Color.Parse(ink));
        var grid = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20) };
        foreach (var kind in IconCatalog.All)
        {
            grid.Children.Add(Cell(kind, foreground));
        }

        var window = new Window
        {
            Width = 1400,
            Height = 1000,
            Background = new SolidColorBrush(Color.Parse(ground)),
            Content = grid,
        };
        window.Show();

        using var frame = BazaarIconTests.Capture(window);

        var inked = BazaarIconTests.Count(frame, p => Math.Abs(p.R - Color.Parse(ground).R) > 40, 0, 0, 1400, 1000);
        Assert.True(inked > 20_000, $"The {name} sheet rendered almost blank ({inked} inked pixels).");
        Save(frame, name);
        window.Close();
    }

    private static Border Cell(IconKind kind, IBrush foreground)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center };
        foreach (var size in _sizes)
        {
            row.Children.Add(new BazaarIcon { Kind = kind, Size = size, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center });
        }

        return new Border
        {
            Width = 226,
            Height = 106,
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    row,
                    new TextBlock { Text = IconCatalog.Key(kind), Foreground = foreground, FontSize = 12, Opacity = 0.75 },
                },
            },
        };
    }

    private static void Save(WriteableBitmap frame, string name)
    {
        if (Environment.GetEnvironmentVariable(_directoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            frame.Save(file, new PngBitmapEncoderOptions());
        }
    }
}

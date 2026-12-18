using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Bazaar.Client.Fonts.Avalonia.Tests;

/// <summary>
/// Renders a type specimen with the three bundled families. The PNG is written only when BAZAAR_SCREENSHOT_DIR is set; the frame
/// must not be blank either way.
/// </summary>
public class TypeSpecimenTests
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    [AvaloniaFact]
    public void Type_specimen_renders_all_three_families()
    {
        var window = new Window
        {
            Width = 760,
            Height = 420,
            Background = Brushes.Black,
            Content = Specimen(),
        };
        window.Show();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        Assert.True(DistinctColours(bitmap) > 8, "The type specimen rendered blank.");

        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, "type-specimen.png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }

        window.Close();
    }

    private static StackPanel Specimen()
    {
        var light = new SolidColorBrush(Color.Parse("#F2F2F2"));
        return new StackPanel
        {
            Margin = new Thickness(32),
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                Text("Codex Alchemist", 28, 600, BazaarFonts.SpaceGrotesk, light),
                Text("Title: agents, group chats and the vault", 22, 600, BazaarFonts.SpaceGrotesk, light),
                Text("Heading: today's changes", 16, 600, BazaarFonts.SpaceGrotesk, light),
                Text("Body: the quick brown fox reviews the pull request and posts a short summary to the group chat.", 14, 400, BazaarFonts.Inter, light),
                Text("Label: UNREAD MENTIONS", 12, 600, BazaarFonts.Inter, light),
                Text("Caption: updated 3 minutes ago", 11, 400, BazaarFonts.Inter, light),
                Text("a1b2c3d $0.042", 13, 400, BazaarFonts.JetBrainsMono, light),
            },
        };
    }

    private static TextBlock Text(string text, double size, int weight, string family, IBrush brush) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontWeight = (FontWeight)weight,
            FontFamily = BazaarFonts.Resolve(family),
            Foreground = brush,
        };

    // Counts distinct colours over a coarse grid. Text gives many; a blank window gives one or two.
    private static int DistinctColours(WriteableBitmap bitmap)
    {
        var colours = new HashSet<int>();
        using var locked = bitmap.Lock();
        for (var y = 0; y < locked.Size.Height; y += 3)
        {
            for (var x = 0; x < locked.Size.Width; x += 3)
            {
                colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
            }
        }

        return colours.Count;
    }
}

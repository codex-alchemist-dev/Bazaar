using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.Mobile.Tests;

/// <summary>
/// Renders a view with a real bundled theme (doc 101 section 7, frames) and saves it as a PNG when <c>BAZAAR_SCREENSHOT_DIR</c> is set.
/// A frame of one flat colour is a blank screen and fails the test.
/// </summary>
internal static class ThemedFrames
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    /// <summary>
    /// Applies the bundled theme <paramref name="name"/> (void, graphite or paper) over the stock Fluent theme with the phone profile, as
    /// the Android head does.
    /// </summary>
    public static void Apply(string name)
    {
        var app = Application.Current ?? throw new InvalidOperationException("No Avalonia application.");
        if (!app.Styles.OfType<FluentTheme>().Any())
        {
            app.Styles.Add(new FluentTheme());
        }

        ThemeApplier.Apply(app, BundledThemes.Load(name), ThemeProfile.Phone);
    }

    /// <summary>
    /// Shows <paramref name="content"/> in a window of the given size, runs <paramref name="shown"/> (for state that needs the visual tree),
    /// and saves the rendered frame as <paramref name="name"/>.png.
    /// </summary>
    public static void Save(Control content, string name, double width, double height, Action? shown = null)
    {
        var window = new Window { Content = content, Width = width, Height = height };
        window.Show();
        try
        {
            shown?.Invoke();
            Capture(window, name);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Saves the rendered frame of an already shown <paramref name="window"/> as <paramref name="name"/>.png.</summary>
    public static void Capture(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    // Counts distinct colours over a coarse grid. Text, borders and fields give many; an empty window gives one or two.
    private static void AssertNotBlank(WriteableBitmap bitmap, string name)
    {
        var colours = new HashSet<int>();
        using var locked = bitmap.Lock();
        var width = locked.Size.Width;
        var height = locked.Size.Height;
        for (var y = 0; y < height; y += 3)
        {
            for (var x = 0; x < width; x += 3)
            {
                colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
            }
        }

        Assert.True(colours.Count > 8, $"The {name} frame rendered blank ({colours.Count} colours).");
    }
}

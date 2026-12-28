using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.RyuseiFuda.Avalonia.Tests;

/// <summary>
/// Applies a real bundled theme (Void, Graphite, Paper) to the test application for one test, and takes it off again on dispose, so
/// the other tests in this project keep the plain Fluent look they were written against.
/// </summary>
internal sealed class BundledTheme : IDisposable
{
    private readonly Application _app = Application.Current!;
    private readonly List<IResourceProvider> _dictionaries;
    private readonly List<IStyle> _styles;
    private readonly ThemeVariant? _variant;

    public BundledTheme(string name)
    {
        _dictionaries = [.. _app.Resources.MergedDictionaries];
        _styles = [.. _app.Styles];
        _variant = _app.RequestedThemeVariant;
        Definition = BundledThemes.Load(name);
        ThemeApplier.Apply(_app, Definition);
    }

    public ThemeDefinition Definition { get; }

    /// <summary>The theme's colour for <paramref name="token"/>, as Avalonia parses it.</summary>
    public global::Avalonia.Media.Color Colour(string token) =>
        global::Avalonia.Media.Color.Parse(AvaloniaThemeGenerator.AvaloniaColour(ThemeTokenFallbacks.Resolve(Definition)[token]));

    public void Dispose()
    {
        foreach (var added in _app.Resources.MergedDictionaries.Except(_dictionaries).ToList()) _app.Resources.MergedDictionaries.Remove(added);
        foreach (var added in _app.Styles.Except(_styles).ToList()) _app.Styles.Remove(added);
        _app.RequestedThemeVariant = _variant;
    }
}

/// <summary>
/// Saves what a headless window shows as a PNG when <c>BAZAAR_SCREENSHOT_DIR</c> is set (pattern of
/// tests/Bazaar.Client.ServerE2E.Tests/Screenshots.cs), and fails on a frame of one flat colour, which is a blank screen.
/// </summary>
internal static class Frames
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    public static void Save(Window window, string name)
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

    // Counts distinct colours over a coarse grid. Text, borders and fields give many; an empty pane gives one or two.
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

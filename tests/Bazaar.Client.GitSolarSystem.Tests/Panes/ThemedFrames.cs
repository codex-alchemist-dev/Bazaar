using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.GitSolarSystem.Tests.Panes;

/// <summary>
/// Applies a bundled theme for one test and puts the application back afterwards, so a test that runs with no theme (and checks a
/// fallback) is not affected by the order the tests run in.
/// </summary>
internal sealed class ThemeScope : IDisposable
{
    private readonly IResourceProvider[] _dictionaries;
    private readonly IStyle[] _styles;
    private readonly ThemeVariant? _variant;

    public ThemeScope(string theme)
    {
        var app = Application.Current!;
        _dictionaries = [.. app.Resources.MergedDictionaries];
        _styles = [.. app.Styles];
        _variant = app.RequestedThemeVariant;
        Apply(theme);
    }

    /// <summary>Switches the live application to <paramref name="theme"/>, as a head does when the person picks one.</summary>
    public static void Apply(string theme)
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load(theme));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The colour the applied theme gives <paramref name="token"/>.</summary>
    public static Color Colour(string token) =>
        Application.Current!.TryGetResource("Bazaar." + token, Application.Current.ActualThemeVariant, out var value) && value is Color colour
            ? colour
            : throw new InvalidOperationException($"The theme has no {token}.");

    public void Dispose()
    {
        Frames.CloseAll();
        var app = Application.Current!;
        app.Resources.MergedDictionaries.Clear();
        foreach (var dictionary in _dictionaries)
        {
            app.Resources.MergedDictionaries.Add(dictionary);
        }

        app.Styles.Clear();
        app.Styles.AddRange(_styles);
        app.RequestedThemeVariant = _variant;
        Dispatcher.UIThread.RunJobs();
    }
}

/// <summary>
/// Saves what a headless window shows as a PNG when <c>BAZAAR_SCREENSHOT_DIR</c> is set (the pattern of the server E2E screenshots).
/// The frame is always checked: one flat colour is a blank screen, and that fails the test.
/// </summary>
internal static class Frames
{
    private static readonly List<Window> _open = [];

    public static Window Show(Control content, double width = 900, double height = 700)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        _open.Add(window);
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("Bazaar.brush.color.background.surface"));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    /// <summary>Closes every window <see cref="Show"/> opened, so none outlives its test.</summary>
    public static void CloseAll()
    {
        foreach (var window in _open)
        {
            window.Close();
        }

        _open.Clear();
    }

    public static void Save(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR") is { Length: > 0 } directory)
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
        for (var y = 0; y < locked.Size.Height; y += 3)
        {
            for (var x = 0; x < locked.Size.Width; x += 3)
            {
                colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
            }
        }

        Assert.True(colours.Count > 8, $"The {name} frame rendered blank ({colours.Count} colours).");
    }
}

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;

namespace Bazaar.Client.FirstRun.Tests;

/// <summary>
/// Test helpers the four first-run view test projects share (linked as source from the sign-in tests): a real bundled theme for one
/// test, a window laid out like the heads' first-run page, the frame saver with its non-blank check, and the Tab order of a window.
/// </summary>
internal static class FirstRunFrames
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    /// <summary>Finds the one control of type <typeparamref name="T"/> with automation id <paramref name="id"/>.</summary>
    public static T Find<T>(Control root, string id) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

    /// <summary>
    /// A window laid out like the heads' first-run page (a scrolling stack with a 16 px margin) on the base background, holding
    /// <paramref name="screens"/>. Shown and settled.
    /// </summary>
    public static Window Page(double width, double height, params Control[] screens)
    {
        var panel = new StackPanel { Spacing = 24, Margin = new Thickness(16) };
        foreach (var screen in screens) panel.Children.Add(screen);
        var window = new Window { Width = width, Height = height, Content = new ScrollViewer { Content = panel } };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        Settle();
        return window;
    }

    /// <summary>Runs queued UI work and a render tick, so posted refreshes and layout land before a check or a frame.</summary>
    public static void Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>
    /// The automation ids Tab visits in <paramref name="window"/>, in order: focus starts on the control with id
    /// <paramref name="firstId"/>, then Tab is pressed until focus comes back round or <paramref name="presses"/> run out.
    /// </summary>
    public static List<string> TabOrder(Window window, string firstId, int presses = 40)
    {
        Find<Control>(window, firstId).Focus(NavigationMethod.Tab);
        var order = new List<string> { firstId };
        for (var i = 0; i < presses; i++)
        {
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle();
            if (window.FocusManager?.GetFocusedElement() is not Control focused) break;
            var id = Owner(focused);
            if (id == firstId) break;
            if (id is not null && order[^1] != id) order.Add(id);
        }

        return order;
    }

    // The nearest automation id at or above a focused control (a text box focuses its inner presenter on some templates).
    private static string? Owner(Control control)
    {
        for (Control? at = control; at is not null; at = at.GetVisualParent() as Control)
        {
            if (AutomationProperties.GetAutomationId(at) is { Length: > 0 } id) return id;
        }

        return null;
    }

    /// <summary>Saves what <paramref name="window"/> shows as a PNG when <c>BAZAAR_SCREENSHOT_DIR</c> is set; fails on a blank frame.</summary>
    public static void Save(Window window, string name)
    {
        Settle();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        AssertNotBlank(bitmap, name);
        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    // Counts distinct colours over a coarse grid. Text, borders and fields give many; an empty page gives one or two.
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

/// <summary>
/// Applies a real bundled theme (Void, Graphite, Paper) to the test application for one test and takes it off again on dispose, so the
/// other tests keep the plain Fluent look they were written against (pattern of tests/Bazaar.Client.Motion.Avalonia.Tests).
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
        ThemeApplier.Apply(_app, BundledThemes.Load(name));
    }

    public void Dispose()
    {
        foreach (var added in _app.Resources.MergedDictionaries.Except(_dictionaries).ToList()) _app.Resources.MergedDictionaries.Remove(added);
        foreach (var added in _app.Styles.Except(_styles).ToList()) _app.Styles.Remove(added);
        _app.RequestedThemeVariant = _variant;
    }
}

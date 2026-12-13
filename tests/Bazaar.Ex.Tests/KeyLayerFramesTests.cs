using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;
using Bazaar.Ex.Head;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Ex.Tests;

/// <summary>
/// Frames of the key layer over a mock shell with the real bundled themes (doc 100 sections 2 and 3): the in-window palette with a
/// typed query and a pick, and which-key after the leader and on <c>?</c>. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c>
/// is set; the non-blank check always runs.
/// </summary>
public class KeyLayerFramesTests
{
    public const string DirectoryVariable = "BAZAAR_SCREENSHOT_DIR";

    // Applies a bundled theme and Fluent for one test and takes them off again, so the other tests keep the bare application.
    private sealed class AppliedTheme : IDisposable
    {
        private readonly Application _app = Application.Current!;
        private readonly List<IResourceProvider> _dictionaries;
        private readonly List<IStyle> _styles;
        private readonly ThemeVariant? _variant;

        public AppliedTheme(string name)
        {
            _dictionaries = [.. _app.Resources.MergedDictionaries];
            _styles = [.. _app.Styles];
            _variant = _app.RequestedThemeVariant;
            _app.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
            ThemeApplier.Apply(_app, BundledThemes.Load(name));
        }

        public void Dispose()
        {
            foreach (var added in _app.Resources.MergedDictionaries.Except(_dictionaries).ToList()) _app.Resources.MergedDictionaries.Remove(added);
            foreach (var added in _app.Styles.Except(_styles).ToList()) _app.Styles.Remove(added);
            _app.RequestedThemeVariant = _variant;
        }
    }

    private sealed record Shot(Window Window, MnemonicHeadHost Host, FakeTimeProvider Time);

    private static async Task<Shot> OpenAsync()
    {
        var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel()) { Time = new FakeTimeProvider() };
        var window = new Window { Width = 1500, Height = 950, Content = MockShell(targets.StatusBar) };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        var host = await MnemonicHeadHost.AttachAsync(
            window,
            Path.Combine(Path.GetTempPath(), "bazaar-key-frames", Guid.NewGuid().ToString("N") + ".json"),
            targets,
            [
                new("gcs.mute", "Mute this chat", "mute"),
                new("vault.search", "Search the Vault", "vsearch"),
                new("builds.open", "Open build health", "builds"),
            ],
            ct: TestContext.Current.CancellationToken);
        targets.Regions.Focus(FocusRegion.Chat);
        Dispatcher.UIThread.RunJobs();
        return new Shot(window, host, (FakeTimeProvider)targets.Time);
    }

    private static void Press(Window window, Key key, string? symbol, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, symbol);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string text)
    {
        foreach (var ch in text)
        {
            Press(window, ch == ' ' ? Key.Space : Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), ch.ToString());
        }
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_palette_opens_in_the_window_with_a_query_and_a_pick(string themeName)
    {
        using var theme = new AppliedTheme(themeName);
        var shot = await OpenAsync();

        Type(shot.Window, "  ");
        Type(shot.Window, "se");
        Press(shot.Window, Key.Down, null);
        var palette = Assert.IsType<MnemonicPaletteView>(shot.Host.Shell.Palette);
        Assert.Equal("se", palette.Query);
        Assert.Equal(1, palette.SelectedIndex);

        Save(shot.Window, $"palette-{themeName}");
        shot.Host.Dispose();
        shot.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task Which_key_shows_after_the_leader_and_a_wait(string themeName)
    {
        using var theme = new AppliedTheme(themeName);
        var shot = await OpenAsync();

        Type(shot.Window, " ");
        shot.Time.Advance(TimeSpan.FromMilliseconds(500));
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<WhichKeyView>(shot.Host.Layer!.WhichKey);

        Save(shot.Window, $"whichkey-leader-{themeName}");
        shot.Host.Dispose();
        shot.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_full_key_list_shows_at_once_on_question_mark(string themeName)
    {
        using var theme = new AppliedTheme(themeName);
        var shot = await OpenAsync();

        Press(shot.Window, Key.OemQuestion, "?", RawInputModifiers.Shift);
        Assert.IsType<WhichKeyView>(shot.Host.Layer!.WhichKey);

        Save(shot.Window, $"whichkey-all-{themeName}");
        shot.Host.Dispose();
        shot.Window.Close();
    }

    // A rail, a chat and a pane column over a status bar that shows the key layer's mode, pending keys, hints and region.
    private static DockPanel MockShell(StatusBarModel bar)
    {
        var rail = Column("color.background.surface", 260, Text("Chats", "font.size.heading"), Text("Release"), Text("Login flow"), Text("Nightly build"), Text("Design review"));
        var panes = Column("color.background.surface", 360, Text("Build health", "font.size.heading"), Text("All checks passed on the last 12 runs."));
        var chat = Column(
            "color.background.base",
            double.NaN,
            Text("Release", "font.size.heading"),
            Text("Charles: staging is green on all checks."),
            Text("Ada: the login flow is ready for review."),
            Text("Grace: the nightly build failed in the server tests."));

        var shell = new DockPanel { LastChildFill = true };
        var status = StatusBar(bar);
        DockPanel.SetDock(status, Dock.Bottom);
        DockPanel.SetDock(rail, Dock.Left);
        DockPanel.SetDock(panes, Dock.Right);
        shell.Children.Add(status);
        shell.Children.Add(rail);
        shell.Children.Add(panes);
        shell.Children.Add(chat);
        return shell;
    }

    private static Border Column(string surface, double width, params Control[] children)
    {
        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(16) };
        foreach (var child in children) stack.Children.Add(child);
        var border = new Border { Width = width, Child = stack };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, surface);
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.subtle");
        border.BorderThickness = new Thickness(1, 0);
        return border;
    }

    private static TextBlock Text(string text, string size = "font.size.body")
    {
        var block = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.primary");
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("Bazaar." + size));
        return block;
    }

    private static Border StatusBar(StatusBarModel bar)
    {
        var line = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
        ThemeBinding.BindBrush(line, TextBlock.ForegroundProperty, "color.text.secondary");
        void Update() => line.Text = string.Join(
            "   ",
            new[] { bar.Mode, bar.Pending, bar.Region, string.Join("  ", bar.Hints.Select(h => $"{h.Keys} {h.Label}")), bar.Notice }.Where(s => s.Length > 0));
        ((INotifyPropertyChanged)bar).PropertyChanged += (_, _) => Update();
        Update();
        var border = new Border { Height = 28, Child = line, BorderThickness = new Thickness(0, 1, 0, 0) };
        ThemeBinding.BindBrush(border, Border.BackgroundProperty, "color.surface.sunken");
        ThemeBinding.BindBrush(border, Border.BorderBrushProperty, "color.border.subtle");
        return border;
    }

    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        using var bitmap = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The headless platform produced no frame.");
        var colours = new HashSet<int>();
        using (var locked = bitmap.Lock())
        {
            for (var y = 0; y < locked.Size.Height; y += 3)
            {
                for (var x = 0; x < locked.Size.Width; x += 3)
                {
                    colours.Add(System.Runtime.InteropServices.Marshal.ReadInt32(locked.Address, (y * locked.RowBytes) + (x * 4)));
                }
            }
        }

        Assert.True(colours.Count > 8, $"The {name} frame rendered blank ({colours.Count} colours).");
        if (Environment.GetEnvironmentVariable(DirectoryVariable) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }
}

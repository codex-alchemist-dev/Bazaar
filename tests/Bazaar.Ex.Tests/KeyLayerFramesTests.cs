using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;
using Bazaar.Contracts.Modules;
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

    private static async Task<Shot> OpenAsync(params ClientCommandContribution[] later)
    {
        // The palette shows each command's module and whether it can run here (doc 41 principle 2): the Vault search has no handler in
        // this head and the release notes module is not loaded.
        var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel())
        {
            Time = new FakeTimeProvider(),
            Catalog = new MnemonicCatalog
            {
                Modules = new Dictionary<string, string> { ["gcs.mute"] = "bazaar.gc", ["vault.search"] = "bazaar.vault", ["builds.open"] = "bazaar.builds", ["builds.dash"] = "bazaar.builds" },
                NotLoaded = [new MnemonicCatalogEntry("notes.send", "Send the release notes", "sendnotes", "bazaar.release-notes", [], [])],
                IsAvailable = id => id != "vault.search",
            },
        };
        var window = new Window { Width = 1500, Height = 950, Content = MockShell(targets.StatusBar, targets.Regions) };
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
                .. later,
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

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_palette_shows_a_later_module_s_conflict_on_both_rows(string themeName)
    {
        using var theme = new AppliedTheme(themeName);
        var shot = await OpenAsync(new ClientCommandContribution("builds.dash", "Build dashboard", "dashboard"));

        Type(shot.Window, "  ");
        Type(shot.Window, "dash");
        var palette = Assert.IsType<MnemonicPaletteView>(shot.Host.Shell.Palette);
        Assert.Equal(2, palette.Shown.Count(r => r.Conflict is not null));

        Save(shot.Window, $"palette-conflict-{themeName}");
        shot.Host.Dispose();
        shot.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_choose_step_asks_which_command_keeps_the_shared_key(string themeName)
    {
        using var theme = new AppliedTheme(themeName);
        var shot = await OpenAsync(new ClientCommandContribution("builds.dash", "Build dashboard", "dashboard"));

        Type(shot.Window, "  ");
        Type(shot.Window, "dash");
        Press(shot.Window, Key.Enter, null);
        Press(shot.Window, Key.Down, null);
        Assert.Equal("builds.dash", Assert.IsType<MnemonicConflictChooser>(shot.Host.Chooser).SelectedCommandId);

        Save(shot.Window, $"conflict-choose-{themeName}");
        shot.Host.Dispose();
        shot.Window.Close();
    }

    // The shell of doc 100 section 2 (rail, chat and pane columns over the live status bar) with a little text in each column.
    private static ShellColumns MockShell(StatusBarModel bar, RegionMap regions) => new(
        Column(Text("Chats", "font.size.heading"), Text("Release"), Text("Login flow"), Text("Nightly build"), Text("Design review")),
        Column(
            Text("Release", "font.size.heading"),
            Text("Charles: staging is green on all checks."),
            Text("Ada: the login flow is ready for review."),
            Text("Grace: the nightly build failed in the server tests.")),
        Column(Text("Build health", "font.size.heading"), Text("All checks passed on the last 12 runs.")),
        bar,
        regions);

    private static StackPanel Column(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 12, Margin = new Thickness(16) };
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }

    private static TextBlock Text(string text, string size = "font.size.body")
    {
        var block = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        ThemeBinding.BindBrush(block, TextBlock.ForegroundProperty, "color.text.primary");
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("Bazaar." + size));
        return block;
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

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Focus;
using Bazaar.Client.Layout;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Settings;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Ex.Tests;

/// <summary>
/// A keyboard walk over the key fixes (doc 100 section 3, Bazaar.Windows.md section 4, doc 41 principle 2): after Space the which-key
/// list shows the go, window, theme and palette groups; <c>wc</c> activates the chat; <c>wi</c> brings the editor tab forward; <c>w</c>
/// opens the window menu; <c>i</c> focuses the chat draft, not the first text box; the palette shows one row per command with its module
/// and availability, and choosing an unavailable one runs nothing and says why in the status bar.
/// </summary>
public class KeysAndPaletteHeadlessTests
{
    // A chat view stand-in: its draft is a text box that comes after another text box in the window, so "first text box" is wrong.
    private sealed class DraftView : Border, IDraftHost
    {
        public TextBox Draft { get; } = new() { Name = "draft" };

        public DraftView() => Child = Draft;

        public bool CanFocusDraft => Draft.IsEffectivelyVisible && Draft.IsEffectivelyEnabled;

        public bool FocusDraft() => Draft.Focus();
    }

    private sealed record Vm(string Kind, string Title) : IPaneViewModel;

    private sealed class MemorySettings : IClientSettings
    {
        public Dictionary<string, string?> Values { get; } = [];

        public event EventHandler<ClientSettingChangedEventArgs>? Changed;

        public string? GetValue(string key) => Values.GetValueOrDefault(key);

        public bool TrySetValue(string key, string? value)
        {
            Values[key] = value;
            Changed?.Invoke(this, new ClientSettingChangedEventArgs(key, value));
            return true;
        }
    }

    private sealed record Walk(Window Window, MnemonicHeadHost Host, MnemonicKeyTargets Targets, FakeTimeProvider Time, Control Tabs, TextBox Search, DraftView Chat, List<string> Ran, MemorySettings Settings, List<string> KeyDowns);

    private static Control TabGroup(params string[] kinds)
    {
        var registry = new PaneRegistry(_ => { });
        foreach (var kind in kinds)
        {
            registry.Register(kind, d => new Vm(d.Kind, d.Title));
        }

        registry.RegisterView<Vm>(vm => new TextBlock { Text = "pane:" + vm.Kind });
        return new LayoutRenderer(registry).Render(new PlacedNode(
            PlacedKind.Tabs, null, null, null, [.. kinds.Select(k => new PlacedNode(PlacedKind.Pane, k, k, null, []))]));
    }

    private static async Task<Walk> StartAsync(bool withEditor = true, bool clipboard = true)
    {
        var tabs = withEditor ? TabGroup("k.one", MnemonicKeyTargets.DefaultIdePaneKind) : TabGroup("k.one", "k.two");
        var search = new TextBox { Name = "search" };
        var chat = new DraftView();
        var shell = new DockPanel { Children = { search, chat, tabs } };
        DockPanel.SetDock(search, Dock.Top);
        DockPanel.SetDock(chat, Dock.Bottom);
        var window = new Window { Width = 1200, Height = 800, Content = shell };
        window.Show();

        var settings = new MemorySettings();
        var time = new FakeTimeProvider();
        var ran = new List<string>();
        var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel())
        {
            TabRoot = () => tabs,
            Time = time,
            VisualSettings = settings,
            Keys = MnemonicKeyOptions.Default with { ClipboardInTextInputs = clipboard },
            Catalog = new MnemonicCatalog
            {
                Modules = new Dictionary<string, string> { ["mod.on"] = "bazaar.mod" },
                NotLoaded = [new MnemonicCatalogEntry("mod.off", "Open the off pane", "offpane", "bazaar.off", [], [])],
                IsAvailable = id => id != NavigationDefaults.SettingsCommandId,
            },
        };
        var dispatcher = new ClientCommandDispatcher();
        dispatcher.Add(_ => true, (id, _) =>
        {
            ran.Add(id);
            return Task.FromResult<string?>(null);
        });
        var host = await MnemonicHeadHost.AttachAsync(
            window,
            Path.Combine(Path.GetTempPath(), "bazaar-keys-palette-tests", Guid.NewGuid().ToString("N") + ".json"),
            targets,
            [new ClientCommandContribution("mod.on", "Mod on", "modon")],
            dispatcher,
            _ => { },
            TestContext.Current.CancellationToken);
        var keyDowns = new List<string>();
        // Seen on the way down to the draft: a key the key layer swallowed arrives already handled.
        chat.Draft.AddHandler(InputElement.KeyDownEvent, (_, e) => keyDowns.Add(e.Handled ? "handled" : e.Key.ToString()), Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        return new Walk(window, host, targets, time, tabs, search, chat, ran, settings, keyDowns);
    }

    private static void Key(Window window, Key key, string? symbol, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, symbol);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string text)
    {
        foreach (var ch in text)
        {
            if (ch == ' ')
            {
                Key(window, Avalonia.Input.Key.Space, " ");
            }
            else
            {
                Key(window, Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), ch.ToString());
            }
        }
    }

    private static void Enter(Window window) => Key(window, Avalonia.Input.Key.Enter, null);

    [AvaloniaFact]
    public async Task Space_shows_the_go_window_theme_and_palette_groups_and_a_group_key_runs_its_command()
    {
        var w = await StartAsync();

        Type(w.Window, " ");
        w.Time.Advance(TimeSpan.FromMilliseconds(500));
        Dispatcher.UIThread.RunJobs();
        var entries = Assert.IsType<WhichKeySheet>(w.Host.Shell.WhichKey).Sections.Single().Entries;
        Assert.Equal(["g", "w", "t", "p", "Space", "?"], entries.Select(e => e.Keys));
        Assert.Equal(["Go to a chat or pane", "Window regions", "Theme", WhichKey.PaletteTitle], entries.Take(4).Select(e => e.Label));

        // Space g d opens the Dashboard with no Enter: a leader sequence with one match runs at once.
        Type(w.Window, "gd");
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(NavigationDefaults.DashboardCommandId, w.Ran);

        // Space t p writes the Paper theme into the person's visual settings.
        Type(w.Window, " tp");
        Assert.Equal("paper", w.Settings.Values[ClientThemeSettings.Key]);

        // Space p opens the palette.
        Type(w.Window, " p");
        Assert.True(w.Host.Shell.IsPaletteOpen);
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task Wc_activates_the_chat_wi_brings_the_editor_forward_and_w_opens_the_window_menu()
    {
        var w = await StartAsync();

        Type(w.Window, "wc");
        Enter(w.Window);
        Assert.Equal(FocusRegion.Chat, w.Targets.Regions.Active);

        Type(w.Window, "wi");
        Enter(w.Window);
        Assert.Equal(FocusRegion.Panes, w.Targets.Regions.Active);
        Assert.Equal(1, LayoutRenderer.SelectedTab(w.Tabs));

        Type(w.Window, "w");
        Enter(w.Window);
        var menu = Assert.IsType<WhichKeySheet>(w.Host.Shell.WhichKey);
        Assert.Equal("Window", menu.Title);
        Assert.Equal(["wc", "wi", "wp", "wr"], menu.Sections.Single().Entries.Select(e => e.Keys));
        Assert.IsType<WhichKeyView>(w.Host.Layer!.WhichKey);
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task Wi_with_no_editor_in_the_layout_says_so_in_the_status_bar()
    {
        var w = await StartAsync(withEditor: false);

        Type(w.Window, "wi");
        Enter(w.Window);

        Assert.Equal("There is no editor in this layout", w.Targets.StatusBar.Notice);
        Assert.False(w.Host.Shell.PaletteRows.Single(r => r.CommandId == NavigationDefaults.WindowIdeCommandId).Available);
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task I_focuses_the_chat_draft_not_the_first_text_box()
    {
        var w = await StartAsync();

        Type(w.Window, "i");

        Assert.Same(w.Chat.Draft, w.Window.FocusManager?.GetFocusedElement());
        Assert.NotSame(w.Search, w.Window.FocusManager?.GetFocusedElement());
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task I_with_a_disabled_draft_falls_back_to_a_text_box_that_can_take_focus()
    {
        var w = await StartAsync();
        w.Chat.Draft.IsEnabled = false;

        Type(w.Window, "i");

        Assert.Same(w.Search, w.Window.FocusManager?.GetFocusedElement());
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task The_palette_has_one_row_per_command_with_module_and_availability_and_an_unavailable_pick_runs_nothing()
    {
        var w = await StartAsync();

        Type(w.Window, "  ");
        var palette = Assert.IsType<MnemonicPaletteView>(w.Host.Shell.Palette);
        Assert.Equal(palette.Shown.Count, palette.Shown.Select(r => r.CommandId).Distinct().Count());
        Assert.Equal("bazaar.mod", palette.Shown.Single(r => r.CommandId == "mod.on").Module);
        var off = palette.Shown.Single(r => r.CommandId == "mod.off");
        Assert.False(off.Available);
        Assert.False(palette.Shown.Single(r => r.CommandId == NavigationDefaults.SettingsCommandId).Available);

        Type(w.Window, "offpane");
        Enter(w.Window);
        await Task.Delay(20, TestContext.Current.CancellationToken);

        Assert.False(w.Host.Shell.IsPaletteOpen);
        Assert.DoesNotContain("mod.off", w.Ran);
        Assert.Equal("Open the off pane needs the bazaar.off module, which is not loaded", w.Targets.StatusBar.Notice);

        // A command that ran comes first the next time the palette opens.
        Type(w.Window, "modon");
        Enter(w.Window);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Contains("mod.on", w.Ran);
        Type(w.Window, "  ");
        Assert.Equal("mod.on", Assert.IsType<MnemonicPaletteView>(w.Host.Shell.Palette).Shown[0].CommandId);
        w.Host.Dispose();
    }

    [AvaloniaTheory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task The_clipboard_setting_decides_whether_paste_reaches_a_text_input(bool clipboard, int expected)
    {
        var w = await StartAsync(clipboard: clipboard);
        Type(w.Window, "i");

        Key(w.Window, Avalonia.Input.Key.V, "v", RawInputModifiers.Control);

        Assert.Equal(expected, w.KeyDowns.Count(k => k == "V"));
        w.Host.Dispose();
    }
}

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Focus;
using Bazaar.Client.Layout;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Panes.Avalonia;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Ex.Tests;

/// <summary>
/// The whole key layer on a mock shell window (doc 100 sections 2 and 3): motions move regions, selections and tabs, the modes switch,
/// the in-window palette opens on Space Space, which-key shows after the leader and a wait or at once on ?, and every step is written
/// to the status bar.
/// </summary>
public class KeyboardWalkHeadlessTests
{
    private sealed class TestList(int count) : Bazaar.Client.Focus.ISelectable
    {
        public int Count { get; } = count;

        public int Selected { get; private set; } = -1;

        public List<int> Activated { get; } = [];

        public event EventHandler? Changed;

        public void Select(int index)
        {
            Selected = index;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Activate() => Activated.Add(Selected);
    }

    private sealed record Vm(string Kind, string Title) : IPaneViewModel;

    private sealed record Walk(Window Window, MnemonicHeadHost Host, MnemonicKeyTargets Targets, FakeTimeProvider Time, Control Tabs, TestList Chat, TextBox Composer, List<string> Ran)
    {
        public StatusBarModel Bar => Targets.StatusBar;
    }

    private static Control TabGroup()
    {
        var registry = new PaneRegistry(_ => { });
        foreach (var kind in new[] { "k.one", "k.two", "k.three" })
        {
            registry.Register(kind, d => new Vm(d.Kind, d.Title));
        }

        registry.RegisterView<Vm>(vm => new TextBlock { Text = "pane:" + vm.Kind });
        return new LayoutRenderer(registry).Render(new PlacedNode(
            PlacedKind.Tabs,
            null,
            null,
            null,
            [new(PlacedKind.Pane, "k.one", "a", null, []), new(PlacedKind.Pane, "k.two", "b", null, []), new(PlacedKind.Pane, "k.three", "c", null, [])]));
    }

    private sealed class FakeRail(int count, int mostRecent, int firstUnread) : IMnemonicChatRail
    {
        public int Count { get; } = count;

        public List<int> Opened { get; } = [];

        public bool Open(int index)
        {
            Opened.Add(index);
            return true;
        }

        public int MostRecentIndex() => mostRecent;

        public int FirstUnreadIndex() => firstUnread;
    }

    private static async Task<Walk> StartAsync(IMnemonicChatRail? rail = null)
    {
        var tabs = TabGroup();
        var composer = new TextBox();
        var shell = new DockPanel { Children = { composer, tabs } };
        DockPanel.SetDock(composer, Dock.Bottom);
        var window = new Window { Width = 1200, Height = 800, Content = shell };
        window.Show();

        var time = new FakeTimeProvider();
        var regions = new RegionMap();
        var chat = new TestList(5);
        regions.Register(FocusRegion.Chat, chat);
        var targets = new MnemonicKeyTargets(regions, new StatusBarModel())
        {
            TabRoot = () => tabs,
            ChatRail = rail,
            Time = time,
        };
        var ran = new List<string>();
        var dispatcher = new ClientCommandDispatcher();
        // Every command runs except settings, which stands for one no module handles in this head.
        dispatcher.Add(id => id != NavigationDefaults.SettingsCommandId, (id, _) =>
        {
            ran.Add(id);
            return Task.FromResult<string?>(null);
        });
        var host = await MnemonicHeadHost.AttachAsync(
            window,
            Path.Combine(Path.GetTempPath(), "bazaar-key-walk-tests", Guid.NewGuid().ToString("N") + ".json"),
            targets,
            [new ClientCommandContribution("test.dashboard", "Dashboard view", "dashview")],
            dispatcher,
            _ => { },
            TestContext.Current.CancellationToken);
        return new Walk(window, host, targets, time, tabs, chat, composer, ran);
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
            else if (char.IsAsciiDigit(ch))
            {
                Key(window, Avalonia.Input.Key.D0 + (ch - '0'), ch.ToString());
            }
            else
            {
                Key(window, Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), ch.ToString());
            }
        }
    }

    private static void Enter(Window window) => Key(window, Avalonia.Input.Key.Enter, null);

    private static void Esc(Window window) => Key(window, Avalonia.Input.Key.Escape, null);

    private static void AssertBar(StatusBarModel bar, string mode, string pending, string region, string notice)
    {
        Assert.Equal(mode, bar.Mode);
        Assert.Equal(pending, bar.Pending);
        Assert.Equal(region, bar.Region);
        Assert.Equal(notice, bar.Notice);
    }

    [AvaloniaFact]
    public async Task The_keyboard_walk_drives_regions_selection_tabs_modes_palette_and_which_key_and_the_status_bar_follows()
    {
        var w = await StartAsync();
        AssertBar(w.Bar, "Normal", "", "", "");

        // h and l walk the regions; the first motion with nothing active lands on chat.
        Type(w.Window, "l");
        Assert.Equal(FocusRegion.Chat, w.Targets.Regions.Active);
        AssertBar(w.Bar, "Normal", "", "Chat", "");
        Type(w.Window, "h");
        Assert.Equal(FocusRegion.Rail, w.Targets.Regions.Active);
        AssertBar(w.Bar, "Normal", "", "Rail", "");
        Type(w.Window, "ll");
        Assert.Equal(FocusRegion.Panes, w.Targets.Regions.Active);
        AssertBar(w.Bar, "Normal", "", "Panes", "");
        Type(w.Window, "h");
        AssertBar(w.Bar, "Normal", "", "Chat", "");

        // j and k move the chat's selection.
        Type(w.Window, "jj");
        Assert.Equal(1, w.Chat.Selected);
        Type(w.Window, "k");
        Assert.Equal(0, w.Chat.Selected);
        AssertBar(w.Bar, "Normal", "", "Chat", "");

        // 3gt selects the third tab; the count and g show as pending on the way.
        Type(w.Window, "3");
        AssertBar(w.Bar, "Normal", "3", "Chat", "");
        Type(w.Window, "g");
        AssertBar(w.Bar, "Normal", "3g", "Chat", "");
        Type(w.Window, "t");
        Assert.Equal(2, LayoutRenderer.SelectedTab(w.Tabs));
        AssertBar(w.Bar, "Normal", "", "Chat", "");
        Type(w.Window, "gt");
        Assert.Equal(0, LayoutRenderer.SelectedTab(w.Tabs));

        // A tab that does not exist says so in the status bar.
        Type(w.Window, "9gt");
        Assert.Equal(0, LayoutRenderer.SelectedTab(w.Tabs));
        AssertBar(w.Bar, "Normal", "", "Chat", "There is no tab 9; there are 3");

        // i enters Insert at the text input; Esc leaves it.
        Type(w.Window, "i");
        AssertBar(w.Bar, "Insert", "", "Chat", "");
        Assert.True(w.Composer.IsFocused);
        Esc(w.Window);
        AssertBar(w.Bar, "Normal", "", "Chat", "");
        Assert.False(w.Composer.IsFocused);

        // :kanban runs the board command through the dispatcher.
        Key(w.Window, Avalonia.Input.Key.OemSemicolon, ":", RawInputModifiers.Shift);
        Assert.Equal("Command", w.Bar.Mode);
        Type(w.Window, "kanban");
        Assert.Equal("Command", w.Bar.Mode);
        Enter(w.Window);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal([NavigationDefaults.RyuseiBoardCommandId], w.Ran);
        AssertBar(w.Bar, "Normal", "", "Chat", "");

        // Space then a wait shows which-key; Esc takes it away.
        Type(w.Window, " ");
        AssertBar(w.Bar, "Normal", "Space", "Chat", "");
        Assert.Contains(w.Bar.Hints, h => h.Keys == "?");
        Assert.Null(w.Host.Shell.WhichKey);
        w.Time.Advance(TimeSpan.FromMilliseconds(499));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.Host.Shell.WhichKey);
        w.Time.Advance(TimeSpan.FromMilliseconds(1));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("After Space", w.Host.Shell.WhichKey?.Title);
        Assert.IsType<WhichKeyView>(w.Host.Layer!.WhichKey);
        Esc(w.Window);
        Assert.Null(w.Host.Shell.WhichKey);
        Assert.Null(w.Host.Layer.WhichKey);
        AssertBar(w.Bar, "Normal", "", "Chat", "");

        // Space Space opens the palette in the window; a typed query and Enter run the pick.
        Type(w.Window, "  ");
        Assert.Equal("Palette", w.Bar.Mode);
        var palette = Assert.IsType<MnemonicPaletteView>(w.Host.Shell.Palette);
        Assert.Contains(palette, w.Window.GetVisualDescendants());
        Type(w.Window, "dashv");
        Assert.Equal("dashv", palette.Query);
        Assert.Equal("test.dashboard", palette.Selected?.CommandId);
        Enter(w.Window);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal([NavigationDefaults.RyuseiBoardCommandId, "test.dashboard"], w.Ran);
        Assert.False(w.Host.Shell.IsPaletteOpen);
        Assert.DoesNotContain(palette, w.Window.GetVisualDescendants());
        AssertBar(w.Bar, "Normal", "", "Chat", "");

        // ? shows the full key list at once, with no wait.
        Key(w.Window, Avalonia.Input.Key.OemQuestion, "?", RawInputModifiers.Shift);
        Assert.Equal("Keys", w.Host.Shell.WhichKey?.Title);
        Assert.IsType<WhichKeyView>(w.Host.Layer.WhichKey);
        Esc(w.Window);
        Assert.Null(w.Host.Shell.WhichKey);

        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task Selection_keys_in_a_region_with_nothing_to_select_say_so_and_a_command_nobody_runs_shows_a_notice()
    {
        var w = await StartAsync();
        w.Targets.Regions.Focus(FocusRegion.Rail);

        Type(w.Window, "j");
        AssertBar(w.Bar, "Normal", "", "Rail", "Nothing to select in the rail yet");

        Type(w.Window, "settings");
        Enter(w.Window);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Empty(w.Ran);
        AssertBar(w.Bar, "Normal", "", "Rail", "No command runs settings here");

        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task The_rail_commands_open_the_counted_newest_or_unread_chat_and_move_to_the_chat_region()
    {
        var rail = new FakeRail(count: 4, mostRecent: 3, firstUnread: -1);
        var w = await StartAsync(rail);
        w.Targets.Regions.Focus(FocusRegion.Panes);

        Type(w.Window, "3ngc");
        Enter(w.Window);
        Assert.Equal([2], rail.Opened);
        AssertBar(w.Bar, "Normal", "", "Chat", "");

        Type(w.Window, "mgc1");
        Enter(w.Window);
        Assert.Equal([2, 0], rail.Opened);

        Type(w.Window, "topgc");
        Enter(w.Window);
        Assert.Equal([2, 0, 3], rail.Opened);

        // Nothing unread: unread falls back to the Dashboard. Each rail command also reached the head, which brings the chat into view.
        Type(w.Window, "unread");
        Enter(w.Window);
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal([2, 0, 3], rail.Opened);
        Assert.Equal(
            [NavigationDefaults.GcFirstCommandId, NavigationDefaults.GcFirstCommandId, NavigationDefaults.GcTopCommandId, NavigationDefaults.DashboardCommandId],
            w.Ran);

        // A row the rail does not have says so.
        Type(w.Window, "9ngc");
        Enter(w.Window);
        Assert.Equal("There is no chat 9 in the rail; it has 4", w.Bar.Notice);

        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task RunMnemonic_runs_a_key_as_if_typed_and_reports_a_key_that_names_nothing()
    {
        // A dashboard row runs the key it shows (doc 100 section 4): unread opens the first unread chat and moves to the chat region,
        // exactly as typing it and pressing Enter would.
        var rail = new FakeRail(count: 4, mostRecent: 3, firstUnread: 1);
        var w = await StartAsync(rail);
        w.Targets.Regions.Focus(FocusRegion.Panes);

        Assert.True(w.Host.Shell.RunMnemonic("unread"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([1], rail.Opened);
        Assert.Equal(FocusRegion.Chat, w.Targets.Regions.Active);

        // A module command reaches the head the same way.
        Assert.True(w.Host.Shell.RunMnemonic("dashview"));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Contains("test.dashboard", w.Ran);

        // A key no command has runs nothing and says so to the caller, which picks the fallback and the words.
        var noticeBefore = w.Bar.Notice;
        var ranBefore = w.Ran.ToArray();
        Assert.False(w.Host.Shell.RunMnemonic("approvals"));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(noticeBefore, w.Bar.Notice);
        Assert.Equal(ranBefore, w.Ran);
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task Enter_and_Esc_with_no_region_active_stay_unhandled_for_the_window()
    {
        var w = await StartAsync();
        var handled = new List<bool>();
        w.Window.KeyDown += (_, e) => handled.Add(e.Handled);

        Enter(w.Window);
        Esc(w.Window);

        Assert.Equal([false, false], handled);
        Assert.Null(w.Targets.Regions.Active);
        w.Host.Dispose();
    }

    [AvaloniaFact]
    public async Task A_palette_key_setting_that_clashes_with_a_mnemonic_falls_back_to_Space_Space_and_mnemonics_stay_on()
    {
        var window = new Window { Content = new Border() };
        window.Show();
        var log = new List<string>();
        var keys = MnemonicKeySettings.Read(key => key == MnemonicKeySettings.PaletteKey ? "n g c 1" : null, MnemonicKeySettings.ClientLeaderKey);
        Assert.Empty(keys.Warnings);
        var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel()) { Keys = keys };

        using var host = await MnemonicHeadHost.AttachAsync(
            window, Path.Combine(Path.GetTempPath(), "bazaar-key-walk-tests", Guid.NewGuid().ToString("N") + ".json"), targets, log: log.Add, ct: TestContext.Current.CancellationToken);

        Assert.True(host.Shell.IsActive);
        Assert.Contains(log, l => l.Contains(MnemonicKeySettings.PaletteKey, StringComparison.Ordinal) && l.Contains("clashes", StringComparison.Ordinal));
        Assert.Equal("  ", host.Targets!.Keys.PaletteText);
        Assert.Same(targets.Regions, host.Targets.Regions);
        Type(window, "  ");
        Assert.True(host.Shell.IsPaletteOpen);
    }

    [AvaloniaFact]
    public async Task A_rail_command_no_pane_handles_shows_no_notice_once_the_rail_opened_the_chat()
    {
        var rail = new FakeRail(count: 2, mostRecent: 0, firstUnread: -1);
        var window = new Window { Content = new Border() };
        window.Show();
        var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel()) { ChatRail = rail };
        using var host = await MnemonicHeadHost.AttachAsync(
            window, Path.Combine(Path.GetTempPath(), "bazaar-key-walk-tests", Guid.NewGuid().ToString("N") + ".json"), targets, dispatcher: new ClientCommandDispatcher(), ct: TestContext.Current.CancellationToken);

        Type(window, "ngc1");
        Enter(window);
        await Task.Delay(20, TestContext.Current.CancellationToken);

        Assert.Equal([0], rail.Opened);
        Assert.Equal("", targets.StatusBar.Notice);
        Assert.Equal("Chat", targets.StatusBar.Region);
    }

    [AvaloniaFact]
    public async Task Adorners_of_the_shell_content_draw_under_the_key_layer_not_over_the_palette()
    {
        var w = await StartAsync();
        var decorator = Assert.IsType<Avalonia.Controls.Primitives.VisualLayerManager>(w.Host.Layer!.Root.Children[0]);

        var adorners = Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(w.Composer);
        Assert.NotNull(adorners);
        Assert.Contains(decorator, adorners.GetVisualAncestors());
        Assert.True(w.Host.Layer.Root.Children.IndexOf(decorator) < w.Host.Layer.Root.Children.Count - 1);
        w.Host.Dispose();
    }
}

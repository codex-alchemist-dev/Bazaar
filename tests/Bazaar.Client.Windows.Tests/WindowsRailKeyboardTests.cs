using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Focus;
using Bazaar.Client.Gc;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;
using Bazaar.Contracts.Wire;
using Bazaar.Ex;
using Bazaar.Ex.Head;

namespace Bazaar.Client.Windows.Tests;

/// <summary>
/// The Windows shell's rail under the keyboard (doc 100 sections 3.3 and 3.5), composed as Program composes it (<see cref="WindowsRail"/>):
/// <c>j</c>, <c>k</c>, <c>gg</c> and <c>G</c> move the rail's selection, Enter opens the selected chat and moves to the chat region,
/// <c>2ngc</c> opens the second row, <c>topgc</c> the newest chat and <c>unread</c> the first unread one, or the Dashboard when none is.
/// Every step writes the status bar. Frames of Void and Paper at 1500x950 go to <c>BAZAAR_SCREENSHOT_DIR</c> when it is set.
/// </summary>
public sealed class WindowsRailKeyboardTests
{
    private static readonly Guid _general = Guid.Parse("0196a6f0-0000-7000-8000-000000000501");
    private static readonly Guid _release = Guid.Parse("0196a6f0-0000-7000-8000-000000000502");
    private static readonly Guid _ada = Guid.Parse("0196a6f0-0000-7000-8000-000000000503");
    private static readonly Guid _design = Guid.Parse("0196a6f0-0000-7000-8000-000000000504");
    private static readonly DateTimeOffset _noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class QuietChat : IChatViewModel
    {
        public ObservableCollection<ChatLine> Lines { get; } = [];

        public string Draft { get; set; } = string.Empty;

        public string Status => "connected";

        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public Task SendDraftAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void Refresh()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed record Walk(Window Window, MnemonicHeadHost Host, WindowsRail Rail, GcListViewModel List, StatusBarModel Bar, List<Guid> Opened, List<string> Requested, Dictionary<Guid, long> Read);

    // The server lists the chats most recently active first; the rail shows the direct message first, then the groups by activity:
    // Ada, release, general, design. Ada has three unread messages; design has no cursor yet, so its count is unknown.
    private static GcListReply Reply() => new(
        [
            new GcListItem(_release, "release", "general", 4, 20, _noon),
            new GcListItem(_ada, "Ada", GcListItemViewModel.DirectMessageKind, 2, 4, _noon.AddHours(-1)),
            new GcListItem(_general, "general", "general", 6, 10, _noon.AddHours(-2)),
            new GcListItem(_design, "design", "general", 3, 30, null),
        ],
        false,
        null);

    private static async Task<Walk> StartAsync(double width = 1500, string? theme = null)
    {
        var opened = new List<Guid>();
        var read = new Dictionary<Guid, long> { [_release] = 20, [_ada] = 1, [_general] = 10 };
        var list = new GcListViewModel(gc => { opened.Add(gc); return new QuietChat(); }, gc => read.TryGetValue(gc, out var seq) ? seq : null);
        list.Apply(Reply());

        var bar = new StatusBarModel();
        // The pane area stays empty here: the rail is what these tests drive. The frames draw the real chat view; the walk leaves it
        // out, which keeps the walk fast (with it, each opened chat builds a full chat view).
        var paneArea = new ContentControl();
        var rail = WindowsRail.Compose(list, theme is null ? null : Bazaar.Client.Chat.ChatViewFactory.Instance, paneArea, bar);
        var window = new Window { Width = width, Height = 950 };
        if (theme is null)
        {
            window.Content = rail.Columns;
        }
        else
        {
            ShellVisuals.InstallColumns(window, rail.Columns, new WindowsMaterialEnvironmentSource(), new FlatPostureSource(), BundledThemes.Load(theme), new MotionSettings(MotionPlatform.Desktop));
        }

        window.Show();
        // Program hands the key layer the same regions and rail (the rail section of CreateMainWindow).
        var targets = new MnemonicKeyTargets(rail.Regions, bar) { ChatRail = rail.ChatRail };
        var host = await MnemonicHeadHost.AttachAsync(
            window,
            Path.Combine(Path.GetTempPath(), "bazaar-windows-rail-tests", Guid.NewGuid().ToString("N") + ".json"),
            targets,
            log: _ => { },
            ct: TestContext.Current.CancellationToken);
        var requested = new List<string>();
        host.Shell.CommandRequested += (_, command) => requested.Add(command.CommandId);
        return new Walk(window, host, rail, list, bar, opened, requested, read);
    }

    private static void Key(Window window, Key key, string? symbol)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, symbol);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string text)
    {
        foreach (var ch in text)
        {
            if (char.IsAsciiDigit(ch))
            {
                Key(window, Avalonia.Input.Key.D0 + (ch - '0'), ch.ToString());
            }
            else
            {
                Key(window, Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), ch.ToString());
            }
        }
    }

    private static void Run(Window window, string mnemonic)
    {
        Type(window, mnemonic);
        Key(window, Avalonia.Input.Key.Enter, null);
    }

    private static Guid? Selected(Walk w) => w.List.Selection.SelectedRow?.GcId;

    [AvaloniaFact]
    public async Task The_keys_move_through_the_rail_and_open_its_chats_and_the_rail_commands_open_real_rows()
    {
        var w = await StartAsync();
        Assert.Same(w.Rail.Regions, w.Rail.Columns.Regions);
        Assert.Same(w.List.Selection, w.Rail.Regions.SelectableOf(FocusRegion.Rail));

        // The first motion activates the chat; h moves to the rail.
        Type(w.Window, "h");
        Type(w.Window, "h");
        Assert.Equal(FocusRegion.Rail, w.Rail.Regions.Active);
        Assert.Equal("Rail", w.Bar.Region);

        // j and k move the selection over the rows as the rail shows them; G and gg go to the last and first.
        Type(w.Window, "j");
        Assert.Equal(_ada, Selected(w));
        Type(w.Window, "jj");
        Assert.Equal(_general, Selected(w));
        Type(w.Window, "k");
        Assert.Equal(_release, Selected(w));
        Type(w.Window, "G");
        Assert.Equal(_design, Selected(w));
        Type(w.Window, "gg");
        Assert.Equal(_ada, Selected(w));
        Assert.Empty(w.Opened);
        Assert.Equal(string.Empty, w.Bar.Notice);

        // Enter opens the selected chat and moves to the chat region.
        Type(w.Window, "j");
        Key(w.Window, Avalonia.Input.Key.Enter, null);
        Assert.Equal([_release], w.Opened);
        Assert.Equal(_release, w.List.CurrentGcId);
        Assert.Equal(FocusRegion.Chat, w.Rail.Regions.Active);
        Assert.Equal("Chat", w.Bar.Region);

        // A count on ngc picks the row as the rail shows it: 3ngc the third, 2ngc the second; ngc1 opens the first.
        Run(w.Window, "3ngc");
        Assert.Equal([_release, _general], w.Opened);
        Assert.Equal(_general, Selected(w));
        Assert.Equal(FocusRegion.Chat, w.Rail.Regions.Active);
        Run(w.Window, "2ngc");
        Assert.Equal(_release, Selected(w));
        Assert.Equal([_release, _general, _release], w.Opened);
        Run(w.Window, "ngc1");
        Assert.Equal([_release, _general, _release, _ada], w.Opened);
        Assert.Equal(_ada, w.List.CurrentGcId);

        // topgc opens the chat with the newest activity, selected in the rail.
        Run(w.Window, "topgc");
        Assert.Equal(_release, w.List.CurrentGcId);
        Assert.Equal(_release, Selected(w));
        Assert.Equal("Chat", w.Bar.Region);
        Assert.Equal(string.Empty, w.Bar.Notice);

        // unread opens the first chat with unread messages.
        Run(w.Window, "unread");
        Assert.Equal(_ada, w.List.CurrentGcId);
        Assert.Equal(_ada, Selected(w));

        // A row the rail does not have says so in the status bar.
        Run(w.Window, "9ngc");
        Assert.Equal("There is no chat 9 in the rail; it has 4", w.Bar.Notice);

        // With everything read, unread hands the Dashboard to the head, as on Linux.
        w.Read[_ada] = 4;
        w.List.Apply(Reply());
        var before = w.Opened.Count;
        Run(w.Window, "unread");
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(before, w.Opened.Count);
        Assert.Contains(NavigationDefaults.DashboardCommandId, w.Requested);

        w.Host.Dispose();
        w.Window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public async Task The_shell_renders_with_the_rail_region_active_and_a_row_selected(string theme)
    {
        using var applied = new AppliedTheme(theme);
        var w = await StartAsync(1500, theme);
        Run(w.Window, "2ngc");
        w.Rail.Regions.Focus(FocusRegion.Rail);
        Type(w.Window, "j");
        w.Window.UpdateLayout();

        Assert.Equal(_general, Selected(w));
        Assert.Equal(_release, w.List.CurrentGcId);
        Assert.Equal("Rail", w.Bar.Region);
        Assert.False(w.Rail.Columns.IsCompact);
        Save(w.Window, $"windows-shell-rail-{theme}-1500");

        w.Host.Dispose();
        w.Window.Close();
    }

    // Saves the frame when BAZAAR_SCREENSHOT_DIR is set, and fails on a frame of one flat colour, which is a blank screen.
    private static void Save(Window window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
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
        if (Environment.GetEnvironmentVariable("BAZAAR_SCREENSHOT_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            using var file = File.Create(Path.Combine(directory, name + ".png"));
            bitmap.Save(file, new PngBitmapEncoderOptions());
        }
    }

    // Applies a bundled theme for one test and takes it off again, so the other tests keep the plain look they were written against.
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
            ThemeApplier.Apply(_app, BundledThemes.Load(name));
        }

        public void Dispose()
        {
            foreach (var added in _app.Resources.MergedDictionaries.Except(_dictionaries).ToList()) _app.Resources.MergedDictionaries.Remove(added);
            foreach (var added in _app.Styles.Except(_styles).ToList()) _app.Styles.Remove(added);
            _app.RequestedThemeVariant = _variant;
        }
    }
}

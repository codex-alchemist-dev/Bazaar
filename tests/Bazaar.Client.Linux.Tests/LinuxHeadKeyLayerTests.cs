using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Linux.Updates;

namespace Bazaar.Client.Linux.Tests;

/// <summary>
/// The Linux head starts the key layer on its window with the shipped module commands (doc 100 section 3): mnemonics resolve and stay
/// on, the keys move the head's own regions and write its status bar, and a module mnemonic the key table cannot hold is logged and named in the status bar, not fatal.
/// </summary>
public sealed class LinuxHeadKeyLayerTests : IDisposable
{
    private readonly string _state = Path.Combine(Path.GetTempPath(), "bazaar-linux-keys-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_state, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [AvaloniaFact]
    public async Task The_opened_window_routes_keys_into_the_heads_regions_and_status_bar()
    {
        var log = new List<string>();
        var paths = new LinuxPaths(_state);
        var updates = UpdateHost.Create(_ => null, _state, _ => { }, TimeProvider.System, action => action());
        await using var head = LinuxHead.Create(new LinuxHeadOptions(null, paths, [], updates, _state, "test", log.Add));

        head.Window.Show();
        for (var i = 0; i < 200 && head.Keys is null; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }

        var keys = Assert.IsType<Bazaar.Ex.Head.MnemonicHeadHost>(head.Keys);
        Assert.True(keys.Shell.IsActive, string.Join(Environment.NewLine, log));
        Assert.Equal("Normal", head.StatusBar.Mode);

        head.Window.KeyPress(Key.L, RawInputModifiers.None, PhysicalKey.None, "l");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(FocusRegion.Chat, head.Regions.Active);
        Assert.Equal("Chat", head.StatusBar.Region);
        head.Window.Close();
    }

    [AvaloniaFact]
    public async Task The_rail_is_the_rail_regions_selectable()
    {
        var paths = new LinuxPaths(_state);
        var updates = UpdateHost.Create(_ => null, _state, _ => { }, TimeProvider.System, action => action());
        await using var head = LinuxHead.Create(new LinuxHeadOptions(null, paths, [], updates, _state, "test", _ => { }));

        // j, k and Enter in the rail act on the GC list (doc 100 section 3.3); with no chats yet it has nothing selected.
        var rail = Assert.IsType<Bazaar.Client.Gc.GcRailSelection>(head.Regions.SelectableOf(FocusRegion.Rail));
        Assert.Equal(-1, rail.Selected);
    }

    [AvaloniaFact]
    public async Task The_panes_region_follows_the_pane_tab_in_front()
    {
        var paths = new LinuxPaths(_state);
        var updates = UpdateHost.Create(_ => null, _state, _ => { }, TimeProvider.System, action => action());
        await using var head = LinuxHead.Create(new LinuxHeadOptions(null, paths, [], updates, _state, "test", _ => { }));

        // One shared hookup for every pane (doc 100 section 3.3): the region forwards to whichever tab's view owns a keyboard list.
        Assert.IsType<Bazaar.Client.Focus.Avalonia.PaneSelectable>(head.Regions.SelectableOf(FocusRegion.Panes));
    }
}

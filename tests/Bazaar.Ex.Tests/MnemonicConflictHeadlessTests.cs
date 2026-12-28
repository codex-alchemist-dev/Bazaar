using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Modules;
using Bazaar.Ex.Head;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Ex.Tests;

/// <summary>
/// The conflict flow of doc 41 principle 6 in a real window, by keyboard alone: a module installed later brings a mnemonic the shell
/// already has, the status bar says so once, the palette shows the conflict on both rows, Enter on one asks which command keeps the key,
/// and the choice is saved as a remap that applies at once and after a restart.
/// </summary>
public class MnemonicConflictHeadlessTests
{
    private static readonly ClientCommandContribution[] _laterModule = [new("builds.dash", "Build dashboard", "dashboard")];

    private sealed record Harness(Window Window, MnemonicHeadHost Host, StatusBarModel Bar, List<string> Ran);

    private static async Task<Harness> StartAsync(string path)
    {
        var targets = new MnemonicKeyTargets(new RegionMap(), new StatusBarModel()) { Time = new FakeTimeProvider() };
        var window = new Window { Width = 1200, Height = 800, Content = new TextBlock { Text = "Chat" } };
        window.Show();
        var host = await MnemonicHeadHost.AttachAsync(window, path, targets, _laterModule, ct: TestContext.Current.CancellationToken);
        var ran = new List<string>();
        host.Shell.CommandInvoked += (_, id) => ran.Add(id);
        Dispatcher.UIThread.RunJobs();
        return new Harness(window, host, targets.StatusBar, ran);
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), "bazaar-conflict-head", Guid.NewGuid().ToString("N") + ".json");

    private static void Press(Window window, Key key, string? symbol = null)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, symbol);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(Window window, string text)
    {
        foreach (var ch in text)
        {
            Press(window, ch == ' ' ? Key.Space : Enum.Parse<Key>(char.ToUpperInvariant(ch).ToString()), ch.ToString());
        }
    }

    // The choice and the remap save through the file store; pump the UI thread until the head has applied them.
    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    // Opens the palette, filters to the shared key, and presses Enter on the row of the given command.
    private static MnemonicPaletteView OpenPaletteOn(Harness h, string commandId)
    {
        Type(h.Window, "  ");
        Type(h.Window, "dashboard");
        var palette = Assert.IsType<MnemonicPaletteView>(h.Host.Shell.Palette);
        while (palette.Selected?.CommandId != commandId)
        {
            var before = palette.SelectedIndex;
            Press(h.Window, Key.Down);
            Assert.NotEqual(before, palette.SelectedIndex);
        }

        return palette;
    }

    [AvaloniaFact]
    public async Task A_later_module_s_conflict_shows_in_the_palette_and_choosing_it_applies_and_survives_a_restart()
    {
        var path = NewPath();
        try
        {
            var h = await StartAsync(path);
            Assert.Equal(
                "Dashboard and Build dashboard share the key dashboard; open the palette with Space Space to choose which keeps it",
                h.Bar.Notice);

            // The palette shows the conflict on both rows, as a caption and the words beside each row.
            var palette = OpenPaletteOn(h, "builds.dash");
            var shown = palette.Shown.Where(r => r.Conflict is not null).ToList();
            Assert.Equal([NavigationDefaults.DashboardCommandId, "builds.dash"], shown.Select(r => r.CommandId));
            var texts = palette.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("Shares the key dashboard with Build dashboard. Choose which keeps it.", texts);
            Assert.Contains("Shares the key dashboard with Dashboard. Choose which keeps it.", texts);
            Assert.Equal(2, texts.Count(t => t == "Key shared"));

            // Enter asks which keeps the key; nothing runs. The shell's command, which has the key now, is picked first.
            Press(h.Window, Key.Enter);
            Assert.Null(h.Host.Shell.Palette);
            Assert.Empty(h.Ran);
            var chooser = Assert.IsType<MnemonicConflictChooser>(h.Host.Chooser);
            Assert.True(h.Host.Layer!.IsSheetOpen);
            Assert.Equal(NavigationDefaults.DashboardCommandId, chooser.SelectedCommandId);
            Assert.True(chooser.IsKeyboardFocusWithin);

            // Down and Enter keep the new module's command on the key.
            Press(h.Window, Key.Down);
            Assert.Equal("builds.dash", chooser.SelectedCommandId);
            Press(h.Window, Key.Enter);
            await UntilAsync(() => h.Host.Runtime.Conflicts.Count == 0);
            Assert.Null(h.Host.Chooser);
            Assert.Null(h.Host.RemapScreen);
            Assert.Equal("Build dashboard keeps dashboard", h.Bar.Notice);

            Type(h.Window, "dashboard");
            Press(h.Window, Key.Enter);
            Assert.Equal(["builds.dash"], h.Ran);
            h.Host.Dispose();
            h.Window.Close();

            // After a restart the choice holds, and the conflict is not announced again.
            var again = await StartAsync(path);
            Assert.Empty(again.Host.Runtime.Conflicts);
            Assert.DoesNotContain("share the key", again.Bar.Notice, StringComparison.Ordinal);
            Type(again.Window, "dashboard");
            Press(again.Window, Key.Enter);
            Assert.Equal(["builds.dash"], again.Ran);
            again.Host.Dispose();
            again.Window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task Keeping_the_shell_command_offers_the_remap_screen_for_the_module_command_and_its_new_key_applies()
    {
        var path = NewPath();
        try
        {
            var h = await StartAsync(path);
            OpenPaletteOn(h, NavigationDefaults.DashboardCommandId);
            Press(h.Window, Key.Enter);
            Press(h.Window, Key.Enter);

            // The module's command lost its only key: the remap screen opens on it with the keyboard in its input.
            await UntilAsync(() => h.Host.RemapScreen is not null);
            var screen = h.Host.RemapScreen!;
            Assert.Equal("builds.dash", screen.SelectedCommandId);
            Assert.Equal("Dashboard keeps dashboard. Type a new key for Build dashboard, or press Esc to leave it without one.", screen.Status);
            Assert.Equal(string.Empty, screen.Rows.Single(r => r.CommandId == "builds.dash").Mnemonic);
            var input = Assert.IsType<TextBox>(h.Window.FocusManager!.GetFocusedElement());

            h.Window.KeyTextInput("bdash");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("bdash", input.Text);
            Press(h.Window, Key.Enter);
            await UntilAsync(() => h.Host.Runtime.Document.Overrides.Any(o => o.CommandId == "builds.dash"));
            Press(h.Window, Key.Escape);
            Assert.Null(h.Host.RemapScreen);

            Type(h.Window, "bdash");
            Press(h.Window, Key.Enter);
            Type(h.Window, "dashboard");
            Press(h.Window, Key.Enter);
            Assert.Equal(["builds.dash", NavigationDefaults.DashboardCommandId], h.Ran);
            Assert.Contains(
                h.Host.Runtime.Document.Overrides,
                o => o.CommandId == NavigationDefaults.DashboardCommandId && o.Mnemonic == "dashboard");
            h.Host.Dispose();
            h.Window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task Esc_in_the_choose_step_leaves_the_conflict_for_later_and_the_shell_keeps_the_key()
    {
        var path = NewPath();
        try
        {
            var h = await StartAsync(path);
            OpenPaletteOn(h, "builds.dash");
            Press(h.Window, Key.Enter);
            Assert.NotNull(h.Host.Chooser);

            Press(h.Window, Key.Escape);

            Assert.Null(h.Host.Chooser);
            Assert.False(h.Host.Layer!.IsSheetOpen);
            Assert.Single(h.Host.Runtime.Conflicts);
            Type(h.Window, "dashboard");
            Press(h.Window, Key.Enter);
            Assert.Equal([NavigationDefaults.DashboardCommandId], h.Ran);
            h.Host.Dispose();
            h.Window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    }
}

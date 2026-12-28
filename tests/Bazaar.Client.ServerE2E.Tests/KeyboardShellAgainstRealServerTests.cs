using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Focus;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Linux;
using Bazaar.Client.Linux.Updates;
using Bazaar.Client.Shell;
using Bazaar.Ex.Head;
using static Bazaar.Client.ServerE2E.Tests.ShellAgainstRealServerTests;

namespace Bazaar.Client.ServerE2E.Tests;

/// <summary>
/// Doc 100 section 6: the Linux shell driven by keyboard alone against a real host made by the create-company flow. No pointer event is
/// sent. Every step asserts what the screen shows (the mode, pending keys and notice in the status bar, the active region, the open tab,
/// the chat text that came back from the host) and is saved as a PNG.
/// </summary>
public sealed class KeyboardShellAgainstRealServerTests(FreshCompanyFixture server) : IClassFixture<FreshCompanyFixture>
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task The_shell_is_driven_by_keyboard_alone_against_the_real_host()
    {
        Assert.SkipWhen(Bazaar.Testing.Postgres.PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");

        await server.PutAgentsOnShiftAsync(_ct);
        var (http, _, token) = await server.CreateCompanyAndSignInAsync("Keys Co", "Keys Owner", _ct);
        using var _ = http;
        var board = await SeedBoardAsync(server, token);

        var state = Path.Combine(Path.GetTempPath(), "bazaar-keys-e2e-" + Guid.NewGuid().ToString("N"));
        var previousUrl = Environment.GetEnvironmentVariable("BAZAAR_SERVER_URL");
        var previousEndpoint = ClientServer.Current;
        Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", server.Origin + "/");
        ClientServer.Use(new ServerEndpoint(new Uri(server.Origin + "/")));
        ClientCredential.Use(() => token);
        var log = new List<string>();
        LinuxHead? head = null;
        try
        {
            LinuxTheme.ApplyAtStart([], _ => null, log.Add);
            var updates = UpdateHost.Create(_ => null, state, _ => { }, TimeProvider.System, action => action());
            head = LinuxHead.Create(new LinuxHeadOptions(null, new LinuxPaths(state), [], updates, state, "e2e", log.Add, board));
            var window = head.Window;
            window.Width = 1500;
            window.Height = 950;
            window.Show();
            var bar = head.StatusBar;
            var regions = head.Regions;
            string Why() => $"Mode={bar.Mode} Pending='{bar.Pending}' Overlay='{bar.Overlay}' Notice='{bar.Notice}' Region='{bar.Region}' Active={regions.Active}"
                + "\nTexts: " + string.Join(" | ", Texts(window)) + "\nLog: " + string.Join("\n", log);

            await WaitForAsync(() => Texts(window).Any(t => t.Contains("General", StringComparison.OrdinalIgnoreCase)) && head.Keys is not null, () => "The shell never listed the company's chat with keys on.\n" + Why());
            await SettleAsync();
            Assert.Null(head.Keys!.LastError);
            await WaitForAsync(() => bar.Connection == ConnectionState.Live, () => "The status bar's connection chip never showed Live (doc 100 section 2).\n" + Why());

            // Three columns, nothing focused (doc 27), Normal mode in the status bar.
            var columns = window.GetVisualDescendants().OfType<ShellColumns>().Single();
            Assert.False(columns.IsCompact);
            Assert.Null(regions.Active);
            Assert.Equal("Normal", bar.Mode);
            Screenshots.Save(window, "40-keys-start");

            // The first motion lands on the chat; h moves to the rail; j moves the rail selection; Enter opens it and returns to the chat.
            Press(window, "j");
            Assert.True(regions.Active == FocusRegion.Chat, "j with nothing focused should activate the chat (doc 100 3.3). " + Why());
            Press(window, "h");
            Assert.True(regions.Active == FocusRegion.Rail, "h should move to the rail. " + Why());
            Screenshots.Save(window, "41-keys-rail");
            Hit(window, Avalonia.Input.Key.Enter);
            Assert.True(regions.Active == FocusRegion.Chat, "Enter in the rail should open the chat and move to it (doc 100 3.3). " + Why());

            // The leader: which-key after the hint delay; leader twice opens the palette inside the window.
            Press(window, " ");
            await WaitForAsync(() => head.Keys.Layer?.WhichKey is { IsVisible: true }, () => "No which-key list after the leader.\n" + Why());
            Screenshots.Save(window, "42-keys-leader-whichkey");
            Press(window, " ");
            Assert.True(bar.Mode == "Palette", "Space Space should open the palette. " + Why());
            var palette = window.GetVisualDescendants().OfType<MnemonicPaletteView>().Single();
            Press(window, "kanb");
            Assert.Equal("kanb", palette.Query);
            Assert.Equal("nav.ryusei.board", palette.Selected?.CommandId);
            Screenshots.Save(window, "43-keys-palette");
            Hit(window, Avalonia.Input.Key.Enter);
            await WaitForAsync(() => Texts(window).Any(t => t.Contains("Write the design doc", StringComparison.Ordinal)), () => "Enter in the palette did not open the board.\n" + Why());
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<MnemonicPaletteView>(), v => v.IsVisible);
            Assert.Equal("Normal", bar.Mode);
            await SettleAsync();
            Screenshots.Save(window, "44-keys-board-from-palette");

            // Command mode: ':' then a name; the bar shows the typed text and the overlay before Enter runs it (doc 41 4.12).
            Press(window, ":dashb");
            Assert.True(bar.Mode == "Command", "':' should enter Command mode. " + Why());
            Assert.Contains("dashb", bar.Pending, StringComparison.Ordinal);
            Press(window, "oard");
            Assert.True(bar.Overlay.Contains("Dashboard", StringComparison.OrdinalIgnoreCase), "The overlay should state what Enter will do (doc 41 4.12). " + Why());
            Screenshots.Save(window, "45-keys-command-mode");
            Hit(window, Avalonia.Input.Key.Enter);
            Assert.Equal("Normal", bar.Mode);
            var tabs = window.GetVisualDescendants().OfType<Button>().Where(b => b.Name == LayoutRenderer.TabName).ToList();
            Assert.True(tabs.Count > 3, "Expected the pane tab strip. " + Why());
            Assert.Equal("bazaar.dashboard", tabs.Single(t => t.Classes.Contains(LayoutRenderer.SelectedClass)).Tag);

            // A count before gt picks the tab (doc 100 3.3: 2gt); gT goes back one.
            Press(window, "3gt");
            Assert.True(tabs.FindIndex(t => t.Classes.Contains(LayoutRenderer.SelectedClass)) == 2, "3gt should select the third tab. " + Why());
            Press(window, "gT");
            Assert.True(tabs.FindIndex(t => t.Classes.Contains(LayoutRenderer.SelectedClass)) == 1, "gT should step back one tab. " + Why());
            Assert.Equal(["bazaar.dashboard", "bazaar.kanban", "bazaar.constellation", "bazaar.vault-search"], tabs.Take(4).Select(t => t.Tag as string));

            // i enters Insert in the chat draft; text and Enter send through the real socket; Esc returns to Normal.
            Press(window, "i");
            Assert.True(bar.Mode == "Insert", "i should enter Insert (DECIDED Bazaar.Windows.md). " + Why());
            var draft = window.GetVisualDescendants().OfType<TextBox>().First(box => box.Name == "DraftBox");
            Assert.True(draft.IsFocused, "i should focus the chat draft. " + Why());
            window.KeyTextInput("Typed with the keyboard only");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Typed with the keyboard only", draft.Text);
            Hit(window, Avalonia.Input.Key.Enter);
            await WaitForAsync(() => Texts(window).Any(t => t.Contains("Typed with the keyboard only", StringComparison.Ordinal)) && string.IsNullOrEmpty(draft.Text), () => "The keyboard-typed message never came back from the host.\n" + Why());
            Hit(window, Avalonia.Input.Key.Escape);
            Assert.Equal("Normal", bar.Mode);
            Assert.False(draft.IsFocused);
            await SettleAsync();
            Screenshots.Save(window, "46-keys-sent-by-keyboard");

            // ngc1 opens the first chat and moves to the chat; topgc opens the most recent one (doc 100 3.5).
            Press(window, "h");
            Press(window, "ngc1");
            Hit(window, Avalonia.Input.Key.Enter);
            Assert.True(regions.Active == FocusRegion.Chat, "ngc1 should open the first chat and move to the chat. " + Why());
            await SettleAsync();
            Assert.True(Texts(window).Count(t => t == "Search chats") == 1, "ngc1 opens the chat in the centre column, not the GC list as a second rail in the pane area (doc 100 3.5). " + Why());
            Press(window, "topgc");
            Hit(window, Avalonia.Input.Key.Enter);
            Assert.True(regions.Active == FocusRegion.Chat, "topgc should leave the chat active. " + Why());
            await WaitForAsync(() => Texts(window).Any(t => t.Contains("Typed with the keyboard only", StringComparison.Ordinal)), () => "The reopened chat lost its earlier messages (doc 27: history pages with gc.history).\n" + Why());

            // ? shows the key help; Esc hides it; Esc again clears the region (nothing focused).
            Press(window, "?");
            await WaitForAsync(() => head.Keys.Layer?.WhichKey is { IsVisible: true }, () => "? showed no key help.\n" + Why());
            Screenshots.Save(window, "47-keys-help");
            Hit(window, Avalonia.Input.Key.Escape);
            Hit(window, Avalonia.Input.Key.Escape);
            Assert.True(regions.Active is null, "Esc with nothing pending should clear the region (doc 100 3.3). " + Why());

            // A name that matches nothing says so in the status bar.
            Press(window, "x");
            Assert.False(string.IsNullOrEmpty(bar.Notice), "A key that matches nothing should leave a notice. " + Why());

            // Under the 1200 px switch one region shows at a time; l and h move between them (doc 100 section 2).
            Hit(window, Avalonia.Input.Key.Escape);
            Press(window, "ll");
            window.Width = 900;
            await SettleAsync();
            Assert.True(columns.IsCompact, "900 px should be compact. " + Why());
            Assert.Equal(regions.Active ?? FocusRegion.Chat, columns.ShownRegion);
            Screenshots.Save(window, "48-keys-compact");
            Press(window, "h");
            await SettleAsync();
            Assert.Equal(regions.Active ?? FocusRegion.Chat, columns.ShownRegion);
            Screenshots.Save(window, "49-keys-compact-after-h");

            // The same shell in Paper (doc 100 section 6: Void and Paper frames), wide again with the board shown.
            window.Width = 1500;
            Press(window, ":kanban");
            Hit(window, Avalonia.Input.Key.Enter);
            Assert.Equal("paper", head.SwitchTheme("paper"));
            await SettleAsync();
            Screenshots.Save(window, "50-keys-paper-board");
            Press(window, ":dashboard");
            Hit(window, Avalonia.Input.Key.Enter);
            await SettleAsync();
            Screenshots.Save(window, "51-keys-paper-dashboard");
            head.SwitchTheme("void");

            Assert.DoesNotContain(log, line => line.Contains("failed", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (head is not null)
            {
                await head.DisposeAsync();
            }

            Environment.SetEnvironmentVariable("BAZAAR_SERVER_URL", previousUrl);
            ClientServer.Use(previousEndpoint);
            ClientCredential.Clear();
            try
            {
                Directory.Delete(state, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task SettleAsync()
    {
        await Task.Delay(800);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    // One key press per character, with the symbol the OS would report (Shift for upper case and for ':' and '?').
    private static void Press(Window window, string text)
    {
        foreach (char c in text)
        {
            var (key, mods) = c switch
            {
                ' ' => (Avalonia.Input.Key.Space, RawInputModifiers.None),
                ':' => (Avalonia.Input.Key.OemSemicolon, RawInputModifiers.Shift),
                '?' => (Avalonia.Input.Key.OemQuestion, RawInputModifiers.Shift),
                >= '0' and <= '9' => (Avalonia.Input.Key.D0 + (c - '0'), RawInputModifiers.None),
                >= 'A' and <= 'Z' => (Avalonia.Input.Key.A + (c - 'A'), RawInputModifiers.Shift),
                _ => (Avalonia.Input.Key.A + (char.ToLowerInvariant(c) - 'a'), RawInputModifiers.None),
            };
            window.KeyPress(key, mods, PhysicalKey.None, c.ToString());
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Hit(Window window, Avalonia.Input.Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }
}

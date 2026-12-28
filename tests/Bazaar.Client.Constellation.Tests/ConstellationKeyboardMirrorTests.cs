using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus;
using Bazaar.Client.Focus.Avalonia;
using Bazaar.Client.Input;
using Bazaar.Client.Shell;
using Bazaar.Contracts.Panes;
using Bazaar.Ex;
using Bazaar.Ex.Head;
using Cdax.Constellation.Renderer;
using Cdax.Constellation.Renderer.Core;

namespace Bazaar.Client.Constellation.Tests;

/// <summary>
/// The Constellation's Vim-style navigation in the shell's key model (doc 100 section 3.3.1; Bazaar.Constellation.md section 1; doc 19,
/// Commands and question 3): the keyboard list mirror is the panes region's selectable, <c>j</c> moves its selection, Enter sends a
/// <c>FocusRequest</c> so the server restructures the graph, <c>+</c> and <c>-</c> zoom, and back, forward and zoom are palette commands
/// with legal mnemonics. No Vulkan device is needed: the pane shows its plain error and the mirror still works.
/// </summary>
public class ConstellationKeyboardMirrorTests
{
    // hub links to three nodes of two kinds; leaf links only to beta, so it is two hops from hub.
    private const string _graph = """
        {"nodes":[
          {"id":"hub","label":"Launch plan","kind":"plan"},
          {"id":"b","label":"Beta research","kind":"research"},
          {"id":"a","label":"Alpha research","kind":"research"},
          {"id":"d","label":"Decision 12","kind":"decision"},
          {"id":"leaf","label":"Leaf note","kind":"note"}],
         "edges":[{"from":"hub","to":"b"},{"from":"a","to":"hub"},{"from":"hub","to":"d"},{"from":"b","to":"leaf"}]}
        """;

    private static ConstellationPaneViewModel Pane() =>
        new(ConstellationTestPanes.Descriptor(PaneKinds.Constellation, _graph));

    [Fact]
    public void Before_any_focus_the_mirror_lists_every_node_by_kind_then_title_with_nothing_selected()
    {
        var mirror = new ConstellationMirror(Pane());

        Assert.Equal(["d", "leaf", "hub", "a", "b"], mirror.Rows.Select(r => r.NodeId));
        Assert.Equal(-1, mirror.Selected);
        Assert.All(mirror.Rows, row => Assert.False(row.IsCentre));
    }

    [Fact]
    public void With_a_focus_the_mirror_is_the_centre_then_its_neighbours_in_a_stable_order()
    {
        var pane = Pane();
        var mirror = new ConstellationMirror(pane);

        pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));

        // Centre, its three neighbours, then the rest of the graph (leaf is two hops away).
        Assert.Equal(["hub", "d", "a", "b", "leaf"], mirror.Rows.Select(r => r.NodeId));
        Assert.True(mirror.Rows[0].IsCentre);
        Assert.Equal([false, true, true, true, false], mirror.Rows.Select(r => r.IsNeighbour));
        Assert.Equal(0, mirror.Selected);
        Assert.Equal("Alpha research, research, linked", mirror.Rows[2].AccessibleName);
        Assert.Equal("Leaf note, note", mirror.Rows[4].AccessibleName);
        Assert.Equal("Launch plan, plan, focused", mirror.Rows[0].AccessibleName);
    }

    [Fact]
    public void Selecting_moves_only_the_selection_and_Activate_sends_a_focus_request_that_recentres_the_mirror()
    {
        var pane = Pane();
        var mirror = new ConstellationMirror(pane);
        var requests = new List<ConstellationFocusRequest>();
        pane.FocusRequested += (_, request) => requests.Add(request);
        pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));
        requests.Clear();

        mirror.Select(3);
        Assert.Empty(requests);
        Assert.Equal("hub", pane.FocusedNodeId);

        mirror.Activate();

        var request = Assert.Single(requests);
        Assert.Equal(new ConstellationFocusRequest(PaneKinds.Constellation, "b"), request);
        Assert.Equal(["b", "leaf", "hub", "d", "a"], mirror.Rows.Select(r => r.NodeId));
        Assert.Equal(0, mirror.Selected);
    }

    [Fact]
    public void Activating_the_centre_sends_nothing()
    {
        var pane = Pane();
        var mirror = new ConstellationMirror(pane);
        pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));
        var requests = new List<ConstellationFocusRequest>();
        pane.FocusRequested += (_, request) => requests.Add(request);

        mirror.Activate();

        Assert.Empty(requests);
    }

    [Fact]
    public void Neighbour_steps_walk_the_focused_nodes_edges_in_both_directions()
    {
        var pane = Pane();
        pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));

        var step = pane.Command(new ConstellationCommand(ConstellationCommandKind.NextNeighbour));

        // The walk ring is ordinal by id: a, b, d. "a" reaches hub only as the edge's source.
        Assert.Equal("a", Assert.Single(step).NodeId);
        Assert.Equal(["hub", "leaf"], pane.Neighbours("b"));
    }

    [Fact]
    public void Plus_and_minus_are_pane_keys_and_letters_are_not()
    {
        var pane = Pane();
        var mirror = new ConstellationMirror(pane);

        Assert.True(mirror.TryHandleKey('+'));
        Assert.Equal(ZoomTier.Mid, pane.ZoomTier);
        Assert.True(mirror.TryHandleKey('-'));
        Assert.Equal(ZoomTier.Far, pane.ZoomTier);
        Assert.False(mirror.TryHandleKey('n'));
        Assert.False(mirror.TryHandleKey('b'));
        Assert.False(mirror.TryHandleKey('*'));
    }

    [Fact]
    public void The_back_forward_and_zoom_commands_have_legal_mnemonics_and_show_in_the_palette()
    {
        var resolution = MnemonicResolver.Resolve(MnemonicHeadSetup.Combine(ConstellationPaneModule.Commands));

        Assert.True(resolution.IsValid, string.Join("; ", resolution.Errors));
        Assert.NotNull(resolution.BuildTable(MnemonicKeyOptions.Default.PaletteKeys));
        var rows = MnemonicListing.Build(resolution.Effective);
        foreach (var command in ConstellationPaneCommands.Commands)
        {
            Assert.True(Bazaar.Contracts.Modules.ClientCommandContribution.IsValidMnemonic(command.Mnemonic));
            Assert.False(MnemonicTable.IsReservedFirstKey(command.Mnemonic[0]));
            Assert.False(MnemonicTable.RequiresCommandPrefix(command.Mnemonic[0]));
            var row = Assert.Single(rows, r => r.CommandId == command.Id && !r.Alias);
            Assert.Equal(command.Mnemonic, row.Mnemonic);
            Assert.StartsWith("Constellation: ", row.Title, StringComparison.Ordinal);
        }

        Assert.Contains(ConstellationPaneCommands.BackCommandId, new ConstellationPaneModule().Manifest.Commands);
    }

    private sealed record Shell(Window Window, ConstellationPaneView View, ConstellationPaneViewModel Pane, RegionMap Regions, StatusBarModel Bar, List<ConstellationFocusRequest> Requests, List<string> Ran);

    // The shell as far as the key layer sees it: the Constellation tab's pane under the panes region, a PaneSelectable over it, the root
    // key layer (MnemonicHost) with the real defaults and the Constellation's commands.
    private static Shell Start()
    {
        var pane = Pane();
        var view = new ConstellationPaneView(pane);
        var body = new Border { Child = view };
        var window = new Window { Content = body, Width = 900, Height = 600 };
        window.Show();
        var regions = new RegionMap();
        regions.Register(FocusRegion.Panes, new PaneSelectable(body));
        var bar = new StatusBarModel();
        var resolution = MnemonicResolver.Resolve(MnemonicHeadSetup.Combine(ConstellationPaneModule.Commands));
        var session = MnemonicSession.TryCreate(resolution, MnemonicKeyOptions.Default.PaletteKeys)!;
        var host = new MnemonicHost(window, session, new MnemonicLiveRegion(), new MnemonicKeyTargets(regions, bar));
        var ran = new List<string>();
        host.CommandInvoked += (_, id) => ran.Add(id);
        var requests = new List<ConstellationFocusRequest>();
        pane.FocusRequested += (_, request) => requests.Add(request);
        regions.Focus(FocusRegion.Panes);
        return new Shell(window, view, pane, regions, bar, requests, ran);
    }

    private static void Press(Window window, Key key, string? symbol = null)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, symbol);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void With_the_panes_region_active_j_moves_the_mirror_Enter_sends_a_focus_request_and_plus_zooms()
    {
        var shell = Start();
        shell.Pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));
        shell.Requests.Clear();
        var list = shell.View.GetVisualDescendants().OfType<ListBox>().Single();

        Press(shell.Window, Key.J, "j");
        Press(shell.Window, Key.J, "j");

        Assert.Equal(2, shell.View.Mirror.Selected);
        Assert.Equal(2, list.SelectedIndex);
        Assert.Empty(shell.Requests);

        Press(shell.Window, Key.Enter);

        var request = Assert.Single(shell.Requests);
        Assert.Equal("a", request.NodeId);
        Assert.Equal("a", shell.Pane.FocusedNodeId);
        Assert.Equal(["a", "hub", "d", "leaf", "b"], shell.View.Mirror.Rows.Select(r => r.NodeId));

        float before = shell.Pane.Camera.Zoom;
        Press(shell.Window, Key.OemPlus, "+");
        Assert.Equal(ZoomTier.Mid, shell.Pane.ZoomTier);
        Assert.True(shell.Pane.Camera.Zoom > before);
        Assert.Equal(string.Empty, shell.Bar.Notice);

        Press(shell.Window, Key.OemMinus, "-");
        Assert.Equal(ZoomTier.Far, shell.Pane.ZoomTier);
        Assert.Equal(FocusRegion.Panes, shell.Regions.Active);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void gg_selects_the_centre_and_G_the_last_row()
    {
        var shell = Start();
        shell.Pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));

        Press(shell.Window, Key.G, "G");
        Assert.Equal(4, shell.View.Mirror.Selected);
        Press(shell.Window, Key.G, "g");
        Press(shell.Window, Key.G, "g");
        Assert.Equal(0, shell.View.Mirror.Selected);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Plus_goes_to_the_pane_only_while_the_panes_region_is_active()
    {
        var shell = Start();
        shell.Regions.Focus(FocusRegion.Chat);

        Press(shell.Window, Key.OemPlus, "+");

        Assert.Equal(ZoomTier.Far, shell.Pane.ZoomTier);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void The_back_command_typed_as_a_mnemonic_returns_to_the_previous_focus()
    {
        var shell = Start();
        shell.Pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));
        shell.Pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "b"));

        foreach (char c in "starback")
        {
            Press(shell.Window, Key.None, c.ToString());
        }

        Press(shell.Window, Key.Enter);

        Assert.Equal([ConstellationPaneCommands.BackCommandId], shell.Ran);
        Assert.True(ConstellationPaneCommands.TryRun(ConstellationPaneCommands.BackCommandId));
        Assert.Equal("hub", shell.Pane.FocusedNodeId);
        shell.Window.Close();
    }

    [AvaloniaFact]
    public void Without_a_Vulkan_device_the_pane_says_what_happened_and_what_to_do()
    {
        var pane = Pane();
        var view = new ConstellationPaneView(pane);
        var window = new Window { Content = view, Width = 900, Height = 600 };
        window.Show();

        var error = view.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Constellation error");
        Assert.True(error.IsVisible);
        Assert.StartsWith("The Constellation cannot draw the graph. ", error.Text, StringComparison.Ordinal);
        Assert.Contains("Open the Constellation in the desktop app", error.Text, StringComparison.Ordinal);
        Assert.Equal(error.Text, Avalonia.Automation.AutomationProperties.GetHelpText(error));
        Assert.DoesNotContain(" · ", error.Text, StringComparison.Ordinal);
        Assert.NotEqual(error.Text!.ToUpperInvariant(), error.Text);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("paper")]
    public void Frame_the_pane_with_the_list_mirror_selection(string theme)
    {
        ThemedFrames.Apply(theme);
        var pane = Pane();
        var view = new ConstellationPaneView(pane);
        Assert.True(view.ApplyFrame(new RenderFrame(1, 1, 2, new float[] { 0, 0, 60, 10, -40, 50, 30, -60, 90, 40 })));
        pane.Command(new ConstellationCommand(ConstellationCommandKind.Focus, "hub"));
        view.Mirror.Select(2);
        ThemedFrames.Save(ThemedFrames.Pane("Constellation", view), "constellation-mirror-" + theme, 1100, 700, () =>
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, view.GetVisualDescendants().OfType<ListBox>().Single().SelectedIndex);
        });
    }
}

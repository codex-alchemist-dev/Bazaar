using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Bazaar.Client.Focus;
using Bazaar.Client.Materials;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Settings;
using Bazaar.Client.Theme;
using Bazaar.Client.Theme.Avalonia;
using ISelectable = Bazaar.Client.Focus.ISelectable;

namespace Bazaar.Client.Shell.Tests;

/// <summary>The desktop shell's three columns, the compact switch and the status bar placement (doc 100 section 2).</summary>
public class ShellColumnsTests
{
    private static (Window Window, ShellColumns Shell, RegionMap Regions) Build(double width, bool rail = true, bool chat = true, bool panes = true)
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("void"));
        var regions = new RegionMap();
        var shell = new ShellColumns(rail ? new Border() : null, chat ? new Border() : null, panes ? new Border() : null, new StatusBarModel(), regions);
        var window = new Window { Width = width, Height = 950, Content = shell };
        window.Show();
        window.UpdateLayout();
        return (window, shell, regions);
    }

    private static double RailToken() => (double)Application.Current!.FindResource("Bazaar.layout.sidebar.width.expanded")!;

    private static double StatusToken() => (double)Application.Current!.FindResource("Bazaar.layout.statusbar.height")!;

    // What a column shows inside the window: its bounds less the pixel each side reaches past the window or its neighbour.
    private static double Visible(Border column, double windowWidth) =>
        Math.Min(column.Bounds.Right, windowWidth) - Math.Max(column.Bounds.Left, 0);

    [AvaloniaFact]
    public void At_1500_wide_the_rail_chat_and_panes_sit_side_by_side_with_the_rail_at_its_token_width()
    {
        var (window, shell, regions) = Build(1500);

        Assert.False(shell.IsCompact);
        Assert.True(shell.RailColumn!.IsVisible && shell.ChatColumn!.IsVisible && shell.PanesColumn!.IsVisible);
        Assert.Equal(RailToken(), shell.RailColumn.Bounds.Right);
        Assert.Equal(shell.RailColumn.Bounds.Right - 1, shell.ChatColumn.Bounds.Left);
        Assert.Equal(shell.ChatColumn.Bounds.Right - 1, shell.PanesColumn.Bounds.Left);
        Assert.True(Visible(shell.PanesColumn, 1500) >= ShellColumns.PanesMinWidth);
        Assert.Equal(1500, shell.PanesColumn.Bounds.Right - 1);
        Assert.InRange(Visible(shell.ChatColumn, 1500) - Visible(shell.PanesColumn, 1500), -2, 2);
        Assert.Equal(RegionMap.Order, regions.VisibleRegions);
        window.Close();
    }

    [AvaloniaFact]
    public void The_columns_stop_above_the_status_bar_which_spans_the_bottom()
    {
        var (window, shell, _) = Build(1500);

        Assert.Equal(StatusToken(), shell.StatusBar.Bounds.Height);
        Assert.Equal(950 - StatusToken(), shell.StatusBar.Bounds.Top);
        Assert.Equal(1500, shell.StatusBar.Bounds.Width);
        // The columns' bottom edge (their ring hairline) is the status bar's top line.
        Assert.Equal(shell.StatusBar.Bounds.Top + 1, shell.ChatColumn!.Bounds.Bottom);
        window.Close();
    }

    [AvaloniaFact]
    public void The_pane_area_never_gets_narrower_than_its_minimum_in_the_wide_layout()
    {
        var (window, shell, _) = Build(1200);

        Assert.False(shell.IsCompact);
        Assert.True(Visible(shell.PanesColumn!, 1200) >= ShellColumns.PanesMinWidth);
        window.Close();
    }

    [AvaloniaFact]
    public void At_900_one_column_shows_and_it_follows_the_active_region()
    {
        var (window, shell, regions) = Build(900);

        Assert.True(shell.IsCompact);
        Assert.Equal(FocusRegion.Chat, shell.ShownRegion);
        Assert.Equal([shell.ChatColumn], new[] { shell.RailColumn!, shell.ChatColumn!, shell.PanesColumn! }.Where(c => c.IsVisible));
        Assert.Equal(900, Visible(shell.ChatColumn!, 900));
        Assert.Equal([FocusRegion.Chat], regions.VisibleRegions);

        regions.Focus(FocusRegion.Rail);
        window.UpdateLayout();
        Assert.Equal([shell.RailColumn], new[] { shell.RailColumn!, shell.ChatColumn!, shell.PanesColumn! }.Where(c => c.IsVisible));
        Assert.Equal([FocusRegion.Rail], regions.VisibleRegions);

        regions.Focus(FocusRegion.Panes);
        window.UpdateLayout();
        Assert.Equal([shell.PanesColumn], new[] { shell.RailColumn!, shell.ChatColumn!, shell.PanesColumn! }.Where(c => c.IsVisible));
        Assert.True(shell.StatusBar.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Resizing_across_the_breakpoint_never_changes_the_active_region()
    {
        var (window, shell, regions) = Build(1500);
        regions.Focus(FocusRegion.Panes);

        window.Width = 900;
        window.UpdateLayout();
        Assert.True(shell.IsCompact);
        Assert.Equal(FocusRegion.Panes, regions.Active);
        Assert.True(shell.PanesColumn!.IsVisible);

        window.Width = 1500;
        window.UpdateLayout();
        Assert.False(shell.IsCompact);
        Assert.Equal(FocusRegion.Panes, regions.Active);
        Assert.True(shell.RailColumn!.IsVisible && shell.ChatColumn!.IsVisible);

        regions.Clear();
        window.Width = 900;
        window.UpdateLayout();
        Assert.Null(regions.Active);
        window.Close();
    }

    [AvaloniaFact]
    public void A_missing_column_gives_its_space_to_the_others()
    {
        var (window, shell, regions) = Build(1500, rail: false, chat: false);

        Assert.Null(shell.RailColumn);
        Assert.Equal(1500, Visible(shell.PanesColumn!, 1500));
        Assert.Equal([FocusRegion.Panes], regions.VisibleRegions);
        window.Close();
    }

    [AvaloniaFact]
    public void The_compact_width_and_status_bar_settings_apply_and_follow_changes()
    {
        var (window, shell, _) = Build(1500);
        var store = new ClientSettingsStore([.. VisualSettings.Definitions, .. ShellLayoutSettings.Definitions]);
        shell.Follow(store, action => action());

        Assert.False(shell.IsCompact);
        Assert.True(store.TrySetValue(ShellLayoutSettings.CompactWidthKey, "1600"));
        window.UpdateLayout();
        Assert.True(shell.IsCompact);

        Assert.True(store.TrySetValue(ShellLayoutSettings.StatusBarKey, "false"));
        window.UpdateLayout();
        Assert.False(shell.StatusBar.IsVisible);
        Assert.Equal(950 + 1, shell.ChatColumn!.Bounds.Bottom);

        Assert.True(store.TrySetValue(ShellLayoutSettings.CompactWidthKey, "300"));
        Assert.Equal(ShellLayoutSettings.MinCompactWidth, shell.CompactWidth);
        shell.Dispose();
        window.Close();
    }

    [Theory]
    [InlineData(null, 1200)]
    [InlineData("900", 900)]
    [InlineData("599", 600)]
    [InlineData("wide", 1200)]
    public void The_compact_width_parses_with_a_floor_of_600(string? stored, int expected)
    {
        Assert.Equal(expected, ShellLayoutSettings.ParseCompactWidth(stored));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("FALSE", false)]
    public void Only_false_hides_the_status_bar(string? stored, bool expected)
    {
        Assert.Equal(expected, ShellLayoutSettings.ParseStatusBar(stored));
    }

    [AvaloniaFact]
    public void Columns_are_flush_on_their_surfaces_and_tagged_as_their_regions()
    {
        var (window, shell, _) = Build(1500);

        Assert.Equal(FocusRegion.Rail, Bazaar.Client.Focus.Avalonia.FocusRing.GetRegion(shell.RailColumn!));
        Assert.Equal(FocusRegion.Chat, Bazaar.Client.Focus.Avalonia.FocusRing.GetRegion(shell.ChatColumn!));
        Assert.Equal(FocusRegion.Panes, Bazaar.Client.Focus.Avalonia.FocusRing.GetRegion(shell.PanesColumn!));
        Assert.All(new[] { shell.RailColumn!, shell.ChatColumn!, shell.PanesColumn! }, c => Assert.Equal(default, c.CornerRadius));
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.surface"), shell.RailColumn!.Background);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.base"), shell.ChatColumn!.Background);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.surface"), shell.PanesColumn!.Background);
        window.Close();
    }

    [AvaloniaFact]
    public void Install_columns_puts_the_shell_in_the_window_through_the_posture_layout()
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("graphite"));
        var window = new Window { Width = 1500, Height = 950 };
        var shell = new ShellColumns(new Border(), new Border(), new Border(), new StatusBarModel(), new RegionMap());
        var env = new MaterialEnvironment(MaterialPlatform.Linux, MicaAvailable: false, AcrylicAvailable: false, TransparencyAvailable: false);

        var visuals = ShellVisuals.InstallColumns(window, shell, new FixedSource(env), new FlatPostureSource(), BundledThemes.Load("graphite"), new MotionSettings(MotionPlatform.Desktop), new NoFrames());
        window.Show();
        window.UpdateLayout();

        Assert.Same(shell, visuals.Columns);
        Assert.Same(visuals.Posture.Panel, window.Content);
        Assert.Same(shell, visuals.Posture.ChatSlot.Content);
        Assert.Equal(1500, shell.Bounds.Width);
        visuals.Dispose();
        window.Close();
    }

    [AvaloniaFact]
    public void Chat_and_panes_follow_their_column_content_unless_the_head_registered_its_own()
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("void"));
        var regions = new RegionMap();
        var railList = new FakeList(5);
        regions.Register(FocusRegion.Rail, railList);
        var board = new HostPane(new FakeList(3));
        var vault = new HostPane(new FakeList(1));
        var body = new ContentControl { Content = board };
        using var shell = new ShellColumns(new Border(), new HostPane(new FakeList(7)), body, new StatusBarModel(), regions);

        Assert.Same(railList, regions.SelectableOf(FocusRegion.Rail));
        Assert.Equal(7, regions.SelectableOf(FocusRegion.Chat)!.Count);
        var panes = regions.SelectableOf(FocusRegion.Panes)!;
        Assert.Equal(3, panes.Count);

        body.Content = vault;
        Assert.Equal(1, panes.Count);
        regions.Focus(FocusRegion.Panes);
        regions.MoveSelection(1);
        Assert.Equal(0, vault.List.Selected);
    }

    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_rail_is_260_px_wide_in_every_bundled_theme(string theme)
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load(theme));
        var shell = new ShellColumns(new Border(), new Border(), new Border(), new StatusBarModel(), new RegionMap());
        var window = new Window { Width = 1500, Height = 950, Content = shell };
        window.Show();
        window.UpdateLayout();

        // Doc 100 section 2: "the GC rail (fixed, 260 px, layout.sidebar.width.expanded)".
        Assert.Equal(260d, RailToken());
        Assert.Equal(260, shell.RailColumn!.Bounds.Right);
        window.Close();
    }

    private static readonly MaterialEnvironment _translucentLinux = new(MaterialPlatform.Linux, TransparencyAvailable: true);

    private static (Window Window, ShellColumns Shell, ShellVisuals Visuals) Install(MaterialEnvironment env, string theme = "void")
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load(theme));
        var window = new Window { Width = 1500, Height = 950 };
        var shell = new ShellColumns(new Border(), new Border(), new Border(), new StatusBarModel(), new RegionMap());
        var visuals = ShellVisuals.InstallColumns(window, shell, new FixedSource(env), new FlatPostureSource(), BundledThemes.Load(theme), new MotionSettings(MotionPlatform.Desktop), new NoFrames());
        window.Show();
        window.UpdateLayout();
        return (window, shell, visuals);
    }

    [AvaloniaFact]
    public void Where_the_material_is_translucent_the_window_material_shows_through_the_rail_and_the_chat_and_panes_stay_opaque()
    {
        var (window, shell, visuals) = Install(_translucentLinux);

        // Doc 93: "Mica or acrylic on window and rail; opaque editor and message list".
        Assert.True(Assert.IsType<SolidColorBrush>(window.Background).Color.A < 255);
        Assert.True(shell.RailShowsBackdrop);
        Assert.Equal(Colors.Transparent, Assert.IsType<ImmutableSolidColorBrush>(shell.RailColumn!.Background).Color);
        Assert.Equal(Colors.Transparent, Assert.IsType<ImmutableSolidColorBrush>(shell.Background).Color);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.base"), shell.ChatColumn!.Background);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.surface"), shell.PanesColumn!.Background);

        // A theme switch re-emits every token; the clear rail stays clear.
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("paper"));
        window.UpdateLayout();
        Assert.Equal(Colors.Transparent, Assert.IsType<ImmutableSolidColorBrush>(shell.RailColumn.Background).Color);
        Assert.Equal(Colors.Transparent, Assert.IsType<ImmutableSolidColorBrush>(shell.Background).Color);
        visuals.Dispose();
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Reduce_transparency_an_opaque_setting_or_no_compositor_keep_the_rail_opaque(bool reduce, bool opaqueSetting, bool noTransparency)
    {
        var env = _translucentLinux with
        {
            ReduceTransparency = reduce,
            Level = opaqueSetting ? MaterialLevel.Opaque : MaterialLevel.Auto,
            TransparencyAvailable = !noTransparency,
        };
        var (window, shell, visuals) = Install(env);

        Assert.Equal(255, Assert.IsType<SolidColorBrush>(window.Background).Color.A);
        Assert.False(shell.RailShowsBackdrop);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.surface"), shell.RailColumn!.Background);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.base"), shell.Background);
        visuals.Dispose();
        window.Close();
    }

    [AvaloniaFact]
    public void A_refresh_after_the_environment_turns_opaque_makes_the_rail_opaque_again()
    {
        var source = new MutableSource(_translucentLinux);
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("graphite"));
        var window = new Window { Width = 1500, Height = 950 };
        var shell = new ShellColumns(new Border(), new Border(), new Border(), new StatusBarModel(), new RegionMap());
        var visuals = ShellVisuals.InstallColumns(window, shell, source, new FlatPostureSource(), BundledThemes.Load("graphite"), new MotionSettings(MotionPlatform.Desktop), new NoFrames());
        window.Show();
        Assert.True(shell.RailShowsBackdrop);

        source.Current = _translucentLinux with { ReduceTransparency = true };
        visuals.Materials.Refresh();

        Assert.False(shell.RailShowsBackdrop);
        Assert.Equal(Application.Current!.FindResource("Bazaar.brush.color.background.surface"), shell.RailColumn!.Background);
        visuals.Dispose();
        window.Close();
    }

    [AvaloniaFact]
    public void The_window_publishes_overlay_and_sheet_materials_translucent_or_on_the_overlay_colour()
    {
        var (window, _, visuals) = Install(_translucentLinux);
        var overlay = Assert.IsType<SolidColorBrush>(window.FindResource(ShellMaterials.OverlayBrushKey));
        var sheet = Assert.IsType<SolidColorBrush>(window.FindResource(ShellMaterials.SheetBrushKey));
        Assert.True(overlay.Color.A < 255);
        Assert.True(sheet.Color.A < 255);
        visuals.Dispose();
        window.Close();

        var (opaqueWindow, _, opaqueVisuals) = Install(_translucentLinux with { ReduceTransparency = true });
        var expected = ((ISolidColorBrush)Application.Current!.FindResource("Bazaar.brush.color.surface.overlay")!).Color;
        Assert.Equal(expected, Assert.IsType<SolidColorBrush>(opaqueWindow.FindResource(ShellMaterials.OverlayBrushKey)).Color);
        Assert.Equal(expected, Assert.IsType<SolidColorBrush>(opaqueWindow.FindResource(ShellMaterials.SheetBrushKey)).Color);
        opaqueVisuals.Dispose();
        opaqueWindow.Close();
    }

    [AvaloniaFact]
    public void When_compact_hides_the_column_with_the_keyboard_focus_the_focus_falls_to_the_column_that_shows()
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("void"));
        var regions = new RegionMap();
        var railButton = new Button { Content = "Row" };
        var shell = new ShellColumns(new Border { Child = railButton }, new Border { Child = new TextBox() }, new Border(), new StatusBarModel(), regions);
        var window = new Window { Width = 1500, Height = 950, Content = shell };
        window.Show();
        window.UpdateLayout();
        railButton.Focus();
        Assert.True(railButton.IsFocused);

        window.Width = 900;
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        Assert.True(shell.IsCompact);
        Assert.False(shell.RailColumn!.IsVisible);
        var focused = Assert.IsAssignableFrom<Visual>(window.FocusManager!.GetFocusedElement());
        Assert.True(ReferenceEquals(focused, shell.ChatColumn) || shell.ChatColumn!.IsVisualAncestorOf(focused));
        // The focus lands on the column, not in its text box, so the key layer stays in Normal mode; the active region is untouched.
        Assert.IsNotType<TextBox>(focused);
        Assert.Null(regions.Active);
        window.Close();
    }

    [AvaloniaFact]
    public void A_compact_switch_moves_no_focus_when_nothing_was_focused_and_carries_focus_that_a_hidden_column_held()
    {
        ThemeApplier.Apply(Application.Current!, BundledThemes.Load("void"));
        var regions = new RegionMap();
        var paneButton = new Button { Content = "Tab" };
        var shell = new ShellColumns(new Border(), new Border(), new Border { Child = paneButton }, new StatusBarModel(), regions);
        var window = new Window { Width = 900, Height = 950, Content = shell };
        window.Show();
        window.UpdateLayout();

        // Nothing focused (doc 27): switching columns focuses nothing.
        regions.Focus(FocusRegion.Panes);
        window.UpdateLayout();
        Assert.True(shell.PanesColumn!.IsVisible);
        Assert.Null(window.FocusManager!.GetFocusedElement());

        // The person focuses a control in the panes; a region motion to the chat hides them, so the focus falls to the chat column.
        paneButton.Focus();
        regions.Focus(FocusRegion.Chat);
        window.UpdateLayout();
        Assert.Same(shell.ChatColumn, window.FocusManager.GetFocusedElement());
        window.Close();
    }

    private sealed class MutableSource(MaterialEnvironment env) : IMaterialEnvironmentSource
    {
        public MaterialEnvironment Current { get; set; } = env;
    }

    private sealed class HostPane(FakeList list) : Border, ISelectableHost
    {
        public FakeList List { get; } = list;

        public ISelectable? Selection => List;
    }

    private sealed class FakeList(int count) : ISelectable
    {
        public int Count { get; } = count;

        public int Selected { get; private set; } = -1;

        public event EventHandler? Changed;

        public void Select(int index)
        {
            Selected = index;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Activate()
        {
        }
    }

    private sealed class FixedSource(MaterialEnvironment env) : IMaterialEnvironmentSource
    {
        public MaterialEnvironment Current { get; } = env;
    }

    private sealed class NoFrames : IFrameDriver
    {
        public void RequestFrame(Action<TimeSpan> callback) => Dispatcher.UIThread.Post(() => callback(TimeSpan.FromSeconds(10)));
    }
}

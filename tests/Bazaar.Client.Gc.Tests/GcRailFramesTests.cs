using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Bazaar.Client.Focus;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Shell;

namespace Bazaar.Client.Gc.Tests;

/// <summary>
/// Frames of the rail with the real bundled themes (doc 101 section 7 "Frames"; unit B3): the rail alone at 260 by 900 in Void,
/// Graphite and Paper, and the rail inside the three-column shell at 1500 by 950 in Void. Ten chats, some unread, one mention, a pinned
/// section and one selected row. PNGs are written only when <c>BAZAAR_SCREENSHOT_DIR</c> is set; the non-blank check always runs.
/// </summary>
public sealed class GcRailFramesTests
{
    [AvaloniaTheory]
    [InlineData("void")]
    [InlineData("graphite")]
    [InlineData("paper")]
    public void The_rail_alone(string themeName)
    {
        using var theme = new BundledTheme(themeName);
        var list = RailFixture.Model();
        list.Choose(RailFixture.Mira);
        var column = new Border { Child = new GcListView(list, () => RailFixture.Now) };
        ThemeBinding.BindBrush(column, Border.BackgroundProperty, "color.background.surface");
        var window = new Window { Width = 260, Height = 900, Content = column };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        Frames.Save(window, "rail-" + themeName);
        window.Close();
    }

    [AvaloniaFact]
    public void The_rail_in_the_shell()
    {
        using var theme = new BundledTheme("void");
        var list = RailFixture.Model();
        list.Choose(RailFixture.Mira);
        var regions = new RegionMap();
        regions.Register(FocusRegion.Rail, list.Selection);
        var rail = new Border { Child = new GcListView(list, () => RailFixture.Now) };
        var chat = new Border { Padding = new Avalonia.Thickness(24), Child = ThemeVisuals.EmptyState("The open chat shows here.", "i", "write a message") };
        var panes = new Border { Padding = new Avalonia.Thickness(24), Child = ThemeVisuals.EmptyState("Panes open here in tabs.", "Space Space", "open the command palette") };
        chat.Child.VerticalAlignment = VerticalAlignment.Top;
        var shell = new ShellColumns(rail, chat, panes, new StatusBarModel(), regions);
        var window = new Window { Width = 1500, Height = 950, Content = shell };
        ThemeBinding.BindBrush(window, TemplatedControl.BackgroundProperty, "color.background.base");
        window.Show();
        regions.Focus(FocusRegion.Rail);
        Dispatcher.UIThread.RunJobs();

        Frames.Save(window, "rail-shell-void");
        shell.Dispose();
        window.Close();
    }
}

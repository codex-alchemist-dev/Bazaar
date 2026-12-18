using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Gc;
using Bazaar.Client.Motion;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Client.Posture;
using Bazaar.Client.Shell;
using Bazaar.Client.Theme;

namespace Bazaar.Client.Windows.Tests;

/// <summary>
/// Doc 101 section 6 and doc 45 section 2.6 on the Windows head, as on Linux: while a first-run screen shows, the panes' socket does
/// not start (a hello sent before sign-in is refused for good) and the rail does not load. When first run completes the socket starts,
/// the rail loads once and every live layout pane reads its model again. Composed as Program composes it: the shell columns of
/// <see cref="WindowsRail"/> behind the gate of <see cref="ShellVisuals.InstallColumns"/>.
/// </summary>
public sealed class WindowsFirstRunHandoverTests
{
    private sealed record Start(Window Window, FirstRunScreen? FirstRun, GcListViewModel List, Func<int> SocketStarts, Func<int> RailLoads, List<string> Reloaded);

    private static Start Compose(bool firstRunShows)
    {
        var firstRun = firstRunShows ? new FirstRunScreen(new Border()) : null;
        var sockets = 0;
        var loads = 0;
        var reloaded = new List<string>();
        var list = new GcListViewModel(_ => null, _ => null);
        var refresh = new PaneRefresh();
        // Two live layout panes; the registry also holds a kind with no live pane, which is a no-op.
        refresh.Register("dashboard", () => { reloaded.Add("dashboard"); return Task.CompletedTask; });
        refresh.Register("kanban", () => { reloaded.Add("kanban"); return Task.CompletedTask; });
        string[] kinds = ["dashboard", "kanban", "vault"];

        // In the order Program runs them in CreateMainWindow.
        WindowsFirstRunHandover.StartSocket(firstRun, () => sockets++);
        WindowsFirstRunHandover.LoadRailAtStart(firstRun, () => loads++, list.ShowSignedOut);
        var rail = WindowsRail.Compose(list, null, new ContentControl(), new StatusBarModel());
        var window = new Window { Width = 1500, Height = 950 };
        ShellVisuals.InstallColumns(
            window,
            rail.Columns,
            new WindowsMaterialEnvironmentSource(),
            new FlatPostureSource(),
            BundledThemes.Load("void"),
            new MotionSettings(MotionPlatform.Desktop),
            firstRun: firstRun,
            shown: () => WindowsFirstRunHandover.AfterFirstRun(() => loads++, refresh, kinds));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return new Start(window, firstRun, list, () => sockets, () => loads, reloaded);
    }

    [AvaloniaFact]
    public async Task During_first_run_the_socket_and_the_rail_wait_and_on_completion_both_start_once_and_the_live_panes_reload()
    {
        var start = Compose(firstRunShows: true);

        Assert.Equal(0, start.SocketStarts());
        Assert.Equal(0, start.RailLoads());
        Assert.Equal(GcListViewModel.StatusSignedOut, start.List.Status);
        Assert.Empty(start.Reloaded);

        start.FirstRun!.Complete();
        Dispatcher.UIThread.RunJobs();
        await Task.Yield();

        Assert.Equal(1, start.SocketStarts());
        Assert.Equal(1, start.RailLoads());
        Assert.Equal(["dashboard", "kanban"], start.Reloaded.Order(StringComparer.Ordinal));

        // Completing again changes nothing: the rail never loads a second time.
        start.FirstRun.Complete();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, start.SocketStarts());
        Assert.Equal(1, start.RailLoads());
        start.Window.Close();
    }

    [AvaloniaFact]
    public void Without_first_run_the_socket_starts_and_the_rail_loads_at_once_and_no_pane_reloads()
    {
        var start = Compose(firstRunShows: false);

        Assert.Equal(1, start.SocketStarts());
        Assert.Equal(1, start.RailLoads());
        Assert.Empty(start.Reloaded);
        start.Window.Close();
    }
}

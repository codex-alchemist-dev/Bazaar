using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Shell;

namespace Bazaar.Client.Windows;

/// <summary>
/// What the Windows head holds back while a first-run screen shows, and does once it completes (doc 101 section 6, doc 45 section 2.6),
/// as the Linux head does. The panes' socket starts only once first run is over: a hello sent before sign-in is refused for good, and
/// the shell would stay offline. The rail loads once, after sign-in, so no load started signed out can land after the real one; and
/// every live layout pane reads its model again, since each was read before the person signed in.
/// </summary>
internal static class WindowsFirstRunHandover
{
    /// <summary>Starts the panes' socket now, or once <paramref name="firstRun"/> completes when a first-run screen shows.</summary>
    public static void StartSocket(FirstRunScreen? firstRun, Action start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (firstRun is null)
        {
            start();
        }
        else
        {
            firstRun.Then(start);
        }
    }

    /// <summary>Loads the rail now, or shows it signed out while a first-run screen shows (<see cref="AfterFirstRun"/> loads it then).</summary>
    public static void LoadRailAtStart(FirstRunScreen? firstRun, Action loadRail, Action showSignedOut)
    {
        ArgumentNullException.ThrowIfNull(loadRail);
        ArgumentNullException.ThrowIfNull(showSignedOut);
        if (firstRun is null)
        {
            loadRail();
        }
        else
        {
            showSignedOut();
        }
    }

    /// <summary>The shell has just shown after first run: the rail loads with the new session and every live pane re-reads its model.</summary>
    /// <param name="loadRail">Loads the rail.</param>
    /// <param name="refresh">The reloads the layout registered for its live panes.</param>
    /// <param name="kinds">The pane kinds the registry holds; a kind with no live pane is a no-op.</param>
    public static void AfterFirstRun(Action loadRail, PaneRefresh refresh, IEnumerable<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(loadRail);
        ArgumentNullException.ThrowIfNull(refresh);
        ArgumentNullException.ThrowIfNull(kinds);
        loadRail();
        foreach (var kind in kinds)
        {
            _ = refresh.RefreshAsync(kind);
        }
    }
}

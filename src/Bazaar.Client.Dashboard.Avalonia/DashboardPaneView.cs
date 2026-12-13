using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace Bazaar.Client.Dashboard;

/// <summary>
/// Builds the dashboard's body for the pane registry (<see cref="DashboardView"/>) and finds its keyboard list again in a pane view,
/// so a head can register the queue for the panes region.
/// </summary>
public static class DashboardPaneView
{
    /// <summary>The dashboard body for <paramref name="dashboard"/>.</summary>
    public static DashboardView Create(DashboardPaneViewModel dashboard) => new(dashboard);

    /// <summary>
    /// The decision queue's keyboard list inside <paramref name="paneView"/> (the dashboard view itself, or a pane view that holds one,
    /// such as the registry's titled view), or null when it holds no dashboard.
    /// </summary>
    public static QueueSelection? SelectionOf(Control paneView)
    {
        ArgumentNullException.ThrowIfNull(paneView);
        return (paneView as DashboardView ?? paneView.GetLogicalDescendants().OfType<DashboardView>().FirstOrDefault())?.Selection;
    }
}

using Bazaar.Client.Gc;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Windows;

/// <summary>
/// The Windows head's layout wiring (doc 41 sections 4.9 and 4.12): the person's <c>layout.json</c> beside the other client files
/// when present, otherwise the default generated from <see cref="DefaultKinds"/>. Used only when nothing else chose the window's
/// panes (<c>--panes</c>, <c>--athanor</c> and the first-run screens keep their own content).
/// </summary>
internal static class WindowsLayout
{
    /// <summary>The default tab order: Dashboard first, then Constellation, the GC pane and Vault search (pager order).</summary>
    public static readonly string[] DefaultKinds =
        [PaneKinds.Dashboard, PaneKinds.Constellation, GcPaneViewModel.PaneKind, PaneKinds.VaultSearch];

    public static HeadLayoutResult Build(PaneRegistry registry, string dataDirectory, Action<string> report)
    {
        var user = HeadLayout.LoadUserLayout(Path.Combine(dataDirectory, HeadLayout.UserLayoutFileName), report);
        return HeadLayout.Build(registry, user, DefaultKinds, report);
    }
}

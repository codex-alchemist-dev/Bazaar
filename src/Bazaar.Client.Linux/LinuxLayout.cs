using Bazaar.Client.Gc;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Linux;

/// <summary>
/// The Linux head's layout wiring (doc 41 sections 4.9 and 4.12, doc 30): the person's <c>layout.json</c> in the state directory
/// when present, otherwise the default generated from <see cref="DefaultKinds"/>. The head uses it only when no flag asked for a
/// particular pane (<c>--athanor</c>, <c>--terminal</c>, <c>--cold-archive</c>).
/// </summary>
internal static class LinuxLayout
{
    /// <summary>The default tab order. With chat settings the GC pane leads, as it did when the window opened on it; otherwise the Dashboard does (doc 28).</summary>
    public static string[] DefaultKinds(bool chatConfigured) => chatConfigured
        ? [GcPaneViewModel.PaneKind, PaneKinds.Dashboard, PaneKinds.Constellation, PaneKinds.VaultSearch]
        : [PaneKinds.Dashboard, PaneKinds.Constellation, GcPaneViewModel.PaneKind, PaneKinds.VaultSearch];

    public static HeadLayoutResult Build(PaneRegistry registry, string stateDirectory, bool chatConfigured, Action<string> report)
    {
        var user = HeadLayout.LoadUserLayout(Path.Combine(stateDirectory, HeadLayout.UserLayoutFileName), report);
        return HeadLayout.Build(registry, user, DefaultKinds(chatConfigured), report);
    }
}

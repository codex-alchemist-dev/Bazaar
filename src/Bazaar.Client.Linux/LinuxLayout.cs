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
    /// <summary>
    /// The default pane tabs (doc 41 section 4.9: GC rail, chat, pane tabs). The GC pane is not a tab: the head puts it beside the tabs as
    /// the chat (<see cref="ChatKind"/>), with its list as the rail, so the tabs hold the Dashboard, the Constellation and the Vault.
    /// </summary>
    public static string[] DefaultKinds(bool chatConfigured) => [PaneKinds.Dashboard, PaneKinds.Constellation, PaneKinds.VaultSearch];

    /// <summary>The pane kind shown beside the tabs as the chat.</summary>
    public static string ChatKind => GcPaneViewModel.PaneKind;

    public static HeadLayoutResult Build(PaneRegistry registry, string stateDirectory, bool chatConfigured, Action<string> report)
    {
        var user = HeadLayout.LoadUserLayout(Path.Combine(stateDirectory, HeadLayout.UserLayoutFileName), report);
        return HeadLayout.Build(registry, user, DefaultKinds(chatConfigured), report, emptyModel: Bazaar.Client.PaneFeeds.PaneEmptyModels.For);
    }
}

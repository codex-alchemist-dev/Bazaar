using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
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
    /// the chat (<see cref="ChatKind"/>), with its list as the rail. The tabs open in doc 100 section 2's default order (Dashboard, Board,
    /// Constellation, Vault), then carry every other pane the head composed, in the manifest's pager order (doc 30 section 1), so no
    /// shipped pane is unreachable.
    /// </summary>
    public static string[] DefaultKinds(PaneRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        string[] first = [PaneKinds.Dashboard, PaneKinds.Kanban, PaneKinds.Constellation, PaneKinds.VaultSearch];
        return [.. first.Concat(registry.Kinds.Where(k => k != ChatKind && !first.Contains(k) && !_needsSelection.Contains(k)))];
    }

    /// <summary>
    /// Panes that open on one repository, pull request, diff or mail the person picked first. They have no empty state to show in a tab, so they
    /// stay out of the default tabs and open from the palette (the head's pane commands) with the thing chosen.
    /// </summary>
    private static readonly HashSet<string> _needsSelection = new(StringComparer.Ordinal) { PaneKinds.GitSolarSystem, "git.view", "git.prs", "git.pr", "git.diff", "bazaar.mail.approval" };

    /// <summary>The pane kind shown beside the tabs as the chat.</summary>
    public static string ChatKind => GcPaneViewModel.PaneKind;

    public static HeadLayoutResult Build(PaneRegistry registry, string stateDirectory, PaneModelFeeds feeds, Action<string> report, PaneRefresh? refresh = null)
    {
        ArgumentNullException.ThrowIfNull(feeds);

        var user = HeadLayout.LoadUserLayout(Path.Combine(stateDirectory, HeadLayout.UserLayoutFileName), report);
        // Panes the server describes open with its model, never an empty one (doc 28); the rest open with their own empty state.
        Task<JsonElement>? Live(string kind) =>
            feeds.Has(kind)
                ? Task.Run(async () => (await feeds.ResolveOrFallbackAsync(kind, PaneTitles.For(kind), Bazaar.Client.PaneFeeds.PaneEmptyModels.For(kind), report).ConfigureAwait(false)).Model)
                : null;
        return HeadLayout.Build(registry, user, DefaultKinds(registry), report, emptyModel: Bazaar.Client.PaneFeeds.PaneEmptyModels.For, liveModel: Live, refresh: refresh);
    }
}

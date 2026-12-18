using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Gc;
using Bazaar.Client.LayoutHost;
using Bazaar.Client.PaneFeeds;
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
    /// <summary>
    /// Panes that open on a repository, pull request, diff or mail the person picked first. They have no empty state to show in a tab,
    /// so they stay out of the default tabs and open from the palette.
    /// </summary>
    private static readonly HashSet<string> _needsSelection = new(StringComparer.Ordinal) { PaneKinds.GitSolarSystem, "git.view", "git.prs", "git.pr", "git.diff", "bazaar.mail.approval" };

    /// <summary>
    /// The default pane tabs (doc 41 section 4.9: GC rail, chat, pane tabs; doc 100 section 2). The GC pane is not a tab: the shell shows
    /// its list as the rail and its chat as the centre column (<see cref="ChatKind"/>). The tabs follow the panes' default order of doc 100
    /// section 2, the Dashboard, the board, the Constellation and the Vault, then every other pane the head composed in the manifest's pager
    /// order, so none is unreachable. The tab strip scrolls. The Linux head uses the same order.
    /// </summary>
    public static string[] DefaultKinds(PaneRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        string[] first = [PaneKinds.Dashboard, PaneKinds.Kanban, PaneKinds.Constellation, PaneKinds.VaultSearch];
        return [.. first.Where(registry.Contains).Concat(registry.Kinds.Where(k => k != ChatKind && !first.Contains(k) && !_needsSelection.Contains(k)))];
    }

    /// <summary>The pane kind the shell shows as the rail and the chat column, never as a tab.</summary>
    public static string ChatKind => GcPaneViewModel.PaneKind;

    public static HeadLayoutResult Build(PaneRegistry registry, string dataDirectory, PaneModelFeeds feeds, Action<string> report, PaneRefresh? refresh = null)
    {
        ArgumentNullException.ThrowIfNull(feeds);

        var user = HeadLayout.LoadUserLayout(Path.Combine(dataDirectory, HeadLayout.UserLayoutFileName), report);
        // Panes the server describes open with its model, never an empty one (doc 28); the rest open with their own empty state.
        Task<JsonElement>? Live(string kind) =>
            feeds.Has(kind)
                ? Task.Run(async () => (await feeds.ResolveOrFallbackAsync(kind, PaneTitles.For(kind), PaneEmptyModels.For(kind), report).ConfigureAwait(false)).Model)
                : null;
        return HeadLayout.Build(registry, user, DefaultKinds(registry), report, emptyModel: PaneEmptyModels.For, liveModel: Live, refresh: refresh);
    }
}

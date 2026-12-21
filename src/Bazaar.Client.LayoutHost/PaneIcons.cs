using Bazaar.Client.Icons;

namespace Bazaar.Client.LayoutHost;

/// <summary>
/// The line icon a pane kind's tab shows beside its title (doc 100 section 2, tab strip; doc 101 section 4). Only kinds with a fitting
/// icon are listed; any other kind gets none, and its tab shows the title alone.
/// </summary>
public static class PaneIcons
{
    private static readonly Dictionary<string, IconKind> _known = new(StringComparer.Ordinal)
    {
        ["bazaar.gc"] = IconKind.Chat,
        ["bazaar.dashboard"] = IconKind.Dashboard,
        ["bazaar.kanban"] = IconKind.Board,
        ["bazaar.ryusei-board-commands"] = IconKind.Board,
        ["bazaar.ryusei-criteria"] = IconKind.Board,
        ["bazaar.constellation"] = IconKind.Constellation,
        ["bazaar.vault-search"] = IconKind.Vault,
        ["bazaar.settings"] = IconKind.Settings,
        ["bazaar.calendar"] = IconKind.Schedule,
        ["bazaar.ryusei-schedule"] = IconKind.Schedule,
        ["bazaar.roadmap"] = IconKind.Roadmap,
        ["bazaar.ryusei-workday"] = IconKind.Workday,
        ["bazaar.skills"] = IconKind.Skills,
        ["bazaar.pull-requests"] = IconKind.PullRequest,
        ["git.prs"] = IconKind.PullRequest,
        ["git.pr"] = IconKind.PullRequest,
        ["bazaar.terminal"] = IconKind.Terminal,
    };

    /// <summary>The icon for <paramref name="kind"/>, or null when the kind has none.</summary>
    public static IconKind? For(string? kind) =>
        kind is not null && _known.TryGetValue(kind, out IconKind icon) ? icon : null;
}

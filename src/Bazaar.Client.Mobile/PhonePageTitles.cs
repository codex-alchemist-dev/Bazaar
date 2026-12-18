using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Mobile;

/// <summary>
/// The names the phone's chat-name strip shows (doc 100 section 5, doc 93 "Desktop and phone split"). The chat page is named by the
/// chat's title, the GC display name the server stores; every other page by its pane's name. Ids and pane kinds are never shown. Pure.
/// </summary>
public static class PhonePageTitles
{
    /// <summary>The GC pane's kind, whose page the chat's title names.</summary>
    public const string ChatPaneKind = "bazaar.gc";

    /// <summary>The chat page's name while the chat's title is not known yet.</summary>
    public const string UnknownChat = "Chats";

    // The desktop tab titles (LayoutHost PaneTitles), copied because the phone shell does not reference the desktop layout host.
    // Kinds not listed fall back to the kind's last segment, as there.
    private static readonly Dictionary<string, string> _known = new(StringComparer.Ordinal)
    {
        ["bazaar.dashboard"] = "Dashboard",
        ["bazaar.constellation"] = "Constellation",
        ["bazaar.vault-search"] = "Vault",
        ["bazaar.kanban"] = "Board",
        ["bazaar.terminal"] = "Terminal",
        ["bazaar.ryusei-schedule"] = "Schedule",
        ["bazaar.roadmap"] = "Roadmap",
        ["bazaar.ryusei-workday"] = "Workday",
        ["bazaar.health"] = "Health",
        ["bazaar.kodo-status"] = "Kodo",
        ["bazaar.kodo-fleet"] = "Fleet",
        ["bazaar.analytics"] = "Analytics",
        ["bazaar.agent-analytics"] = "Agent analytics",
        ["bazaar.twin"] = "Twin",
        ["bazaar.archive"] = "Archive",
        ["bazaar.company-memory"] = "Company memory",
        ["bazaar.hive"] = "Hive",
        ["bazaar.community-drafts"] = "Drafts",
        ["bazaar.community-log"] = "Community log",
        ["bazaar.org"] = "Org chart",
        ["bazaar.calendar"] = "Calendar",
        ["bazaar.interrupt-stack"] = "Interrupts",
        ["bazaar.approvals"] = "Approvals",
        ["bazaar.cold-archive"] = "Cold archive",
        ["bazaar.git-solar-system"] = "Solar system",
        ["bazaar.alerts"] = "Alerts",
        ["bazaar.observatory"] = "Observatory",
        ["bazaar.settings"] = "Settings",
        ["bazaar.council"] = "Council",
        ["bazaar.presence"] = "Presence",
        ["bazaar.talent-pool"] = "Talent pool",
        ["bazaar.company-growth"] = "Add agent or chat",
        ["bazaar.skills"] = "Skills",
        ["bazaar.souls"] = "Souls",
        ["bazaar.pull-requests"] = "Pull requests",
        ["bazaar.mail.quarantine"] = "Mail quarantine",
        ["bazaar.mail.mailbox"] = "Mailbox",
        ["bazaar.mail.approval"] = "Mail approvals",
        ["bazaar.mail.dns"] = "Mail DNS",
        ["bazaar.replay"] = "Time Machine",
        ["bazaar.gmt-review"] = "Genetic memory",
        ["bazaar.portability"] = "Portability",
        ["bazaar.support"] = "Support",
        ["bazaar.support.report"] = "Report a problem",
        ["bazaar.support.queue"] = "Support queue",
        ["bazaar.status-incidents"] = "Status incidents",
        ["bazaar.status-incidents.publish"] = "Publish status",
        ["bazaar.reimport"] = "Re-import",
        ["bazaar.hardware"] = "Hardware",
        ["bazaar.watchdog"] = "Watchdog",
        ["bazaar.sleep-wake"] = "Sleep and wake",
    };

    /// <summary>The strip's name for a page holding <paramref name="kinds"/>: each pane's name, joined with a comma when a page pairs two.</summary>
    /// <param name="kinds">The pane kinds on the page, in order.</param>
    /// <param name="chatTitle">The open chat's title, or null while it is not known.</param>
    public static string For(IReadOnlyList<string> kinds, string? chatTitle)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return string.Join(", ", kinds.Select(kind => Title(kind, chatTitle)));
    }

    /// <summary>
    /// The name of one pane: the chat's title for the GC pane (<see cref="UnknownChat"/> while it is not known), a known pane name, else
    /// the kind's last dotted segment in sentence case ("bazaar.approvals" gives "Approvals").
    /// </summary>
    public static string Title(string kind, string? chatTitle)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        if (string.Equals(kind, ChatPaneKind, StringComparison.Ordinal))
        {
            return string.IsNullOrWhiteSpace(chatTitle) ? UnknownChat : chatTitle.Trim();
        }

        if (_known.TryGetValue(kind, out string? known))
        {
            return known;
        }

        string last = kind[(kind.LastIndexOf('.') + 1)..].Replace('-', ' ').Replace('_', ' ').Trim();
        return last.Length == 0 ? kind : char.ToUpperInvariant(last[0]) + last[1..];
    }

    /// <summary>The title of the chat <paramref name="gcId"/> in a <c>gc.list</c> answer, or null when the list does not hold it or it has none.</summary>
    public static string? ChatTitleFrom(GcListReply reply, Guid gcId)
    {
        ArgumentNullException.ThrowIfNull(reply);
        string? title = reply.Items.FirstOrDefault(item => item.GcId == gcId)?.Title;
        return string.IsNullOrWhiteSpace(title) ? null : title.Trim();
    }
}

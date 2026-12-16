namespace Bazaar.Client.LayoutHost;

/// <summary>The name a person sees for a pane kind: on its tab and above its body. Kinds are ids ("bazaar.vault-search"), never shown raw.</summary>
public static class PaneTitles
{
    private static readonly Dictionary<string, string> _known = new(StringComparer.Ordinal)
    {
        ["bazaar.gc"] = "Chats",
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
        ["bazaar.memory-inbox"] = "Memory inbox",
        ["bazaar.souls"] = "Souls",
        ["bazaar.pull-requests"] = "Pull requests",
        ["git.view"] = "Repository",
        ["git.prs"] = "Pull requests",
        ["git.pr"] = "Pull request",
        ["git.diff"] = "Diff",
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

    /// <summary>The title for <paramref name="kind"/>: a known name, else its last dotted segment in sentence case ("acme.release-notes" gives "Release notes").</summary>
    public static string For(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        if (_known.TryGetValue(kind, out string? known))
        {
            return known;
        }

        string last = kind[(kind.LastIndexOf('.') + 1)..].Replace('-', ' ').Replace('_', ' ');
        return last.Length == 0 ? kind : char.ToUpperInvariant(last[0]) + last[1..];
    }
}

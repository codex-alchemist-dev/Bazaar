using System.Text.Json;

namespace Bazaar.Contracts.Panes;

/// <summary>
/// A declarative pane the server sends to clients (doc 20). The client maps <see cref="Kind"/> to a
/// view model; an unknown kind falls back to the generic tree view. The model is data, never code.
/// </summary>
/// <param name="Kind">Namespaced pane kind, for example <see cref="PaneKinds.Kanban"/> or <c>godot.scene-tree</c>.</param>
/// <param name="Title">Heading shown on the pane.</param>
/// <param name="Capability">Capability that backs the pane, or an empty string for first-party panes.</param>
/// <param name="Model">Kind-specific payload.</param>
public sealed record PaneDescriptor(string Kind, string Title, string Capability, JsonElement Model);

/// <summary>Kinds of the first-party panes every client ships with.</summary>
public static class PaneKinds
{
    /// <summary>Kanban dependency board (doc 12).</summary>
    public const string Kanban = "bazaar.kanban";

    /// <summary>Calcinato terminal pane: a shell or server terminal in the modal emulator (doc 55, section 5.4).</summary>
    public const string Terminal = "bazaar.terminal";

    /// <summary>Start-screen dashboard of what changed while away (CLAUDE.md, client start screen).</summary>
    public const string Dashboard = "bazaar.dashboard";

    /// <summary>Constellation 2D view of the Vault's knowledge graph (doc 19).</summary>
    public const string Constellation = "bazaar.constellation";

    /// <summary>Vault search pane: search the Vault over GET /vault/search and open a result (doc 18).</summary>
    public const string VaultSearch = "bazaar.vault-search";

    /// <summary>RyuseiFuda micro schedule: the per-agent triggers that wake agents (doc 38, layer 2).</summary>
    public const string RyuseiSchedule = "bazaar.ryusei-schedule";

    /// <summary>RyuseiFuda owner board commands: create a board, pin a card, add or remove an edge (doc 12, Owner board commands).</summary>
    public const string RyuseiBoardCommands = "bazaar.ryusei-board-commands";

    /// <summary>RyuseiFuda acceptance criteria: each card's criteria and who passed them (doc 12, Acceptance contract).</summary>
    public const string RyuseiCriteria = "bazaar.ryusei-criteria";

    /// <summary>RyuseiFuda objective roadmap: phases, objectives and task progress (doc 38, layer 3).</summary>
    public const string Roadmap = "bazaar.roadmap";

    /// <summary>RyuseiFuda Workday: the macro board's team schedule, grouped by owner (doc 38, layer 1).</summary>
    public const string Workday = "bazaar.ryusei-workday";

    /// <summary>Health: per-project health block from the metric rollups (doc 25, Health and Analytics).</summary>
    public const string Health = "bazaar.health";

    /// <summary>Kodo monitor status: the live health state, score and controls of the server and its Kodo (doc 46 section 14.2, view 1).</summary>
    public const string KodoStatus = "bazaar.kodo-status";

    /// <summary>Kodo monitor fleet: every device Kodo watches, worst first (doc 46 section 14.2, view 7).</summary>
    public const string KodoFleet = "bazaar.kodo-fleet";

    /// <summary>Analytics: rollup trends, project morale signals and the optional per-agent view (doc 25).</summary>
    public const string Analytics = "bazaar.analytics";

    /// <summary>Digital Twin project card: facts and prose pages (doc 25).</summary>
    public const string Twin = "bazaar.twin";

    /// <summary>Bazaar Archive: read-only book with chapter navigation (doc 25).</summary>
    public const string Archive = "bazaar.archive";

    /// <summary>Company Memory decision chain (doc 25).</summary>
    public const string CompanyMemory = "bazaar.company-memory";

    /// <summary>Hive Mind owner grant matrix and labelled copies (doc 25).</summary>
    public const string Hive = "bazaar.hive";
    /// <summary>Community draft review: outbound posts waiting for the owner's approval (doc 36, work package 8).</summary>
    public const string CommunityDrafts = "bazaar.community-drafts";

    /// <summary>Community log: what agents did on outside platforms, never what they said (doc 36, work package 9).</summary>
    public const string CommunityLog = "bazaar.community-log";

    /// <summary>Org chart: reports-to and loan edges, by company or project lens (doc 24 section 5).</summary>
    public const string Org = "bazaar.org";

    /// <summary>Company calendar: a month grid of plans, releases and vacations (doc 24 section 5).</summary>
    public const string Calendar = "bazaar.calendar";

    /// <summary>Interrupt stacks: agents with a pushed frame, depth 0 to 2 (doc 24 section 5).</summary>
    public const string InterruptStack = "bazaar.interrupt-stack";

    /// <summary>Approvals on the phone: pending approval cards with approve, reject and detail (doc 29 Approvals).</summary>
    public const string Approvals = "bazaar.approvals";

    /// <summary>Cold-storage Archive: owner-only list, archive, verify, restore report and search over the archive routes (doc 25 "Archive cold storage", PROPOSED).</summary>
    public const string ColdArchive = "bazaar.cold-archive";

    /// <summary>Git Solar System: the solar-system view of one repository's history (doc 19, Git Solar System client module).</summary>
    public const string GitSolarSystem = "bazaar.git-solar-system";

    /// <summary>Agent analytics: per-agent throughput, review pass rate and revert rate, framed as what would help the company, never a ranking (doc 25).</summary>
    public const string AgentAnalytics = "bazaar.agent-analytics";

    /// <summary>Alerts: the live alerts by tier, with acknowledge, snooze and resolve (docs/design/96 section 7, WP-A6).</summary>
    public const string Alerts = "bazaar.alerts";

    /// <summary>Observatory: usage today, usage by source and agent, and lane state, read from the server's dashboard card (docs/design/23, Client views).</summary>
    public const string Observatory = "bazaar.observatory";

    /// <summary>Settings: the registry-driven settings pane every head loads (doc 03 settings registry, doc 28).</summary>
    public const string Settings = "bazaar.settings";

    /// <summary>Council: the owner's escalated votes awaiting a decision (docs/design/10, Escalation).</summary>
    public const string Council = "bazaar.council";

    /// <summary>Presence: the agents' current presence rows, one per agent (docs/design/23, Client views).</summary>
    public const string Presence = "bazaar.presence";

    /// <summary>Talent Pool: template versions whose tool grants wait for the owner's approval (doc 25, Talent Pool; doc 32 section 5a).</summary>
    public const string TalentPool = "bazaar.talent-pool";

    /// <summary>Company growth: the owner hires an agent and opens a chat at run time (doc 45 section 1.15b, Client screens, PROPOSED).</summary>
    public const string CompanyGrowth = "bazaar.company-growth";

    /// <summary>Skills: the owner reviews, approves (device-signed), grants and revokes digest-bound skills (doc 99 section 3.8, PROPOSED).</summary>
    public const string Skills = "bazaar.skills";

    /// <summary>Memory inbox: the owner reviews held memory candidates, promotes or rejects them, and orders an agent's notes erased (doc 08 section 7.7, PROPOSED).</summary>
    public const string MemoryInbox = "bazaar.memory-inbox";

    /// <summary>Souls: an agent's profile card and version history from the read-only profile route (doc 07, Read-only profile route).</summary>
    public const string Souls = "bazaar.souls";

    /// <summary>Pull requests: the server-proxied PR list and one PR's summary, with no merge on this pane (doc 21, Client PR wire; doc 29).</summary>
    public const string PullRequests = "bazaar.pull-requests";

    /// <summary>Mail quarantine: the daily digest and held-message metadata, never a body (doc 22, Client mail screens WP12, PROPOSED).</summary>
    public const string MailQuarantine = "bazaar.mail.quarantine";

    /// <summary>Mail mailbox: the Bazaar-managed mailbox as plain text, no HTML and no remote content (doc 22, Client mail screens WP12, PROPOSED).</summary>
    public const string MailMailbox = "bazaar.mail.mailbox";

    /// <summary>Mail approval card: a hard-tainted outbound send waiting for the owner (doc 22, Client mail screens WP12, PROPOSED).</summary>
    public const string MailApproval = "bazaar.mail.approval";

    /// <summary>Support: my tickets and the thread of one (docs/design/77 section 11.1, PROPOSED).</summary>
    public const string Support = "bazaar.support";

    /// <summary>Support report form: subject, category, body and links, with the open public incidents shown first (docs/design/77 section 11.1, PROPOSED).</summary>
    public const string SupportReport = "bazaar.support.report";

    /// <summary>Support staff queue: every ticket with take, assign, internal notes and status (docs/design/77 section 11.1, PROPOSED).</summary>
    public const string SupportQueue = "bazaar.support.queue";

    /// <summary>Status incidents: components, drafts, the editor with linter messages and the exact public preview (docs/design/77 section 11.2, PROPOSED).</summary>
    public const string StatusIncidents = "bazaar.status-incidents";

    /// <summary>Status incidents publish view: the preview, the diff from the last snapshot, sink freshness and publish (docs/design/77 section 11.2, PROPOSED).</summary>
    public const string StatusPublish = "bazaar.status-incidents.publish";

    /// <summary>Re-import: the three-way conflict review of one session (docs/design/76 section 7, PROPOSED).</summary>
    public const string Reimport = "bazaar.reimport";

    /// <summary>Issue Filer holds: the redacted drafts waiting for approval or rejection (docs/design/70 section 12, PROPOSED).</summary>
    public const string IssueFilerHolds = "bazaar.issue-filer.holds";

    /// <summary>Hardware: this device's probed facts and tiers (docs/design/74 section 5.6, PROPOSED).</summary>
    public const string Hardware = "bazaar.hardware";

    /// <summary>Watchdog Monitor sub-view: liveness of the watched services (docs/design/75 WP15, PROPOSED).</summary>
    public const string Watchdog = "bazaar.watchdog";

    /// <summary>Sleep-wake Monitor sub-view: which services sleep, wake and when (docs/design/75 WP15, PROPOSED).</summary>
    public const string SleepWake = "bazaar.sleep-wake";

    /// <summary>Mail DNS: the DNS checker report as rows with a status chip and fix hint (doc 22, Client mail screens WP12, PROPOSED).</summary>
    public const string MailDns = "bazaar.mail.dns";
}

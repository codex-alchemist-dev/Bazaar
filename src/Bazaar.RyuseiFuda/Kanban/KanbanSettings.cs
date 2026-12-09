using Bazaar.Server.Settings;
using Cdax.Settings;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>What happens to downstream In progress tasks when a Done task reopens (doc 12, <c>kanban.reopen_downstream</c>).</summary>
public enum KanbanReopenDownstream
{
    /// <summary>The downstream tasks show Blocked, and the assignee posts a decision. The shipped default.</summary>
    Hold,

    /// <summary>The downstream tasks move to Ready with a GC line.</summary>
    ReturnReady,
}

/// <summary>Who may start a Blocked task (doc 12, <c>kanban.blocked_start_roles</c>).</summary>
public enum KanbanBlockedStartRoles
{
    /// <summary>Only the owner. The shipped default.</summary>
    Owner,

    /// <summary>The owner or the assignee.</summary>
    OwnerOrAssignee,
}

/// <summary>How a passed due date is handled (doc 12, <c>kanban.due_mode</c>). Hard is not implemented; the deadline scanner refuses it.</summary>
public enum KanbanDueMode
{
    /// <summary>A passed due date emits an event and changes no state. The shipped default.</summary>
    Soft,

    Hard,
}

/// <summary>Who may pin a message into a task (doc 12, <c>kanban.pin_permission</c>).</summary>
public enum KanbanPinAccess
{
    /// <summary>Any GC member. The shipped default.</summary>
    AnyMember,

    Owner,
}

/// <summary>What happens to a card whose PR closes unmerged (doc 12, <c>kanban.pr_closed_unmerged</c>).</summary>
public enum KanbanPrClosedUnmerged
{
    /// <summary>The card stays In review and is flagged. The shipped default.</summary>
    HoldFlagged,

    /// <summary>The card moves to Backlog with a GC reason.</summary>
    ReturnBacklog,
}

/// <summary>Which boards the macro board shows (doc 12, <c>kanban.board_scope</c>).</summary>
public enum KanbanBoardScope
{
    /// <summary>One project's board. The shipped default.</summary>
    Project,

    /// <summary>Every project on one board.</summary>
    Global,
}

/// <summary>
/// The Kanban board's operator and project settings (doc 12, Settings table). The host adds <see cref="All"/> to its settings
/// registry through <see cref="KanbanSettingContribution"/>. Each floor the doc names is a validator.
/// </summary>
public static class KanbanSettings
{
    /// <summary>The shipped <c>kanban.max_tasks_per_project</c> (doc 12, Limits).</summary>
    public const int DefaultMaxTasksPerProject = 10_000;

    public static readonly SettingKey<bool> AutoReady = new(
        "kanban.auto_ready", true, BazaarSettingScopes.Project, SettingRole.Owner,
        "Whether a Backlog task moves to Ready when its last blocker is Done.");

    public static readonly SettingKey<KanbanReopenDownstream> ReopenDownstream = new(
        "kanban.reopen_downstream", KanbanReopenDownstream.Hold, BazaarSettingScopes.Project, SettingRole.Owner,
        "What downstream In progress tasks do when a Done task reopens: hold or return_ready.");

    public static readonly SettingKey<KanbanBlockedStartRoles> BlockedStartRoles = new(
        "kanban.blocked_start_roles", KanbanBlockedStartRoles.Owner, BazaarSettingScopes.Project, SettingRole.Owner,
        "Who may start a Blocked task: owner, or owner_or_assignee.", ApprovalTier.Tier2);

    public static readonly SettingKey<int> ReviewMinLinks = new(
        "kanban.review_min_links", 1, BazaarSettingScopes.Project, SettingRole.Owner,
        "PR or commit links an In progress task needs before it moves to Review, 0 to 5.", validate: Between(0, 5));

    public static readonly SettingKey<bool> ReviewerUngatedDone = new(
        "kanban.reviewer_ungated_done", true, BazaarSettingScopes.Project, SettingRole.Owner,
        "Whether a reviewer may move an ungated task to Done.");

    public static readonly SettingKey<bool> AbandonedSatisfiesBlockers = new(
        "kanban.abandoned_satisfies_blockers", false, BazaarSettingScopes.Project, SettingRole.Owner,
        "Whether an abandoned blocker counts as done for its dependents.", ApprovalTier.Tier2);

    public static readonly SettingKey<KanbanDueMode> DueMode = new(
        "kanban.due_mode", KanbanDueMode.Soft, BazaarSettingScopes.Project, SettingRole.Owner,
        "How a passed due date is handled: soft (an event only) or hard (refuses Ready to In progress; not implemented yet).");

    public static readonly SettingKey<bool> AcceptanceRequired = new(
        "kanban.acceptance_required", false, BazaarSettingScopes.Project, SettingRole.Owner,
        "Whether a task needs an acceptance list, every criterion passed by the verifier or a named reviewer, before it moves to Done. Never loosens the transition table.");

    public static readonly SettingKey<KanbanPinAccess> PinPermission = new(
        "kanban.pin_permission", KanbanPinAccess.AnyMember, BazaarSettingScopes.Project, SettingRole.Owner,
        "Who may pin a message into a task: any_member or owner.");

    public static readonly SettingKey<KanbanPrClosedUnmerged> PrClosedUnmerged = new(
        "kanban.pr_closed_unmerged", KanbanPrClosedUnmerged.HoldFlagged, BazaarSettingScopes.Project, SettingRole.Owner,
        "What a card does when its PR closes unmerged: hold_flagged or return_backlog.");

    public static readonly SettingKey<KanbanBoardScope> BoardScope = new(
        "kanban.board_scope", KanbanBoardScope.Project, SettingScope.Install, SettingRole.Owner,
        "Whether the board shows one project or every project: project or global.");

    public static readonly SettingKey<int> MaxBlockersPerTask = new(
        "kanban.max_blockers_per_task", BlockerGraph.DefaultMaxBlockersPerTask, SettingScope.Install, SettingRole.Owner,
        "Most blockers one task may have. Bounds the cycle check.", validate: AtLeast(1));

    public static readonly SettingKey<int> MaxTasksPerProject = new(
        "kanban.max_tasks_per_project", DefaultMaxTasksPerProject, SettingScope.Install, SettingRole.Owner,
        "Most tasks one project may hold. Bounds the cycle check.", validate: AtLeast(1));

    /// <summary>Every registered <c>kanban.*</c> key, in doc 12's table order.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        AutoReady, ReopenDownstream, BlockedStartRoles, ReviewMinLinks, ReviewerUngatedDone, AbandonedSatisfiesBlockers,
        DueMode, AcceptanceRequired, PinPermission, PrClosedUnmerged, BoardScope, MaxBlockersPerTask, MaxTasksPerProject,
    ];

    private static Func<int, string?> AtLeast(int min) =>
        value => value >= min ? null : $"must be at least {min}; got {value}.";

    private static Func<int, string?> Between(int min, int max) =>
        value => value >= min && value <= max ? null : $"must be from {min} to {max}; got {value}.";
}

/// <summary>The Kanban component's contribution to the settings registry.</summary>
public sealed class KanbanSettingContribution : ISettingContribution
{
    public IReadOnlyList<SettingDefinition> Settings => KanbanSettings.All;
}

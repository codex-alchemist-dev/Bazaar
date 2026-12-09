namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>Operator settings the task service reads (doc 12, Settings). Defaults are the shipped values.</summary>
public sealed record TaskServiceOptions
{
    /// <summary>kanban.auto_ready: Backlog dependents move to Ready when their last blocker is Done.</summary>
    public bool AutoReady { get; init; } = true;

    /// <summary>kanban.review_min_links, 0 to 5: PR or commit links needed for In progress to Review.</summary>
    public int ReviewMinLinks
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 5);
            field = value;
        }
    } = 1;

    /// <summary>kanban.reviewer_ungated_done: a reviewer may move an ungated task to Done.</summary>
    public bool ReviewerUngatedDone { get; init; } = true;

    /// <summary>kanban.acceptance_required: a task with no acceptance list cannot move Review to Done (doc 12, Acceptance contract, PROPOSED).</summary>
    public bool AcceptanceRequired { get; init; }

    /// <summary>kanban.pin_permission: who may pin a message into a task. Owner means only the owner, and system imports.</summary>
    public KanbanPinAccess PinPermission { get; init; } = KanbanPinAccess.AnyMember;

    /// <summary>kanban.max_tasks_per_project: the largest project graph the cycle check runs on. Above it, a new edge is refused (doc 12, Limits).</summary>
    public int MaxTasksPerProject
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = KanbanSettings.DefaultMaxTasksPerProject;

    /// <summary>kanban.max_blockers_per_task.</summary>
    public int MaxBlockersPerTask
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = BlockerGraph.DefaultMaxBlockersPerTask;
}

public enum TransitionStatus
{
    Applied,

    /// <summary>A guard or rule refused the move. Nothing changed (a refused start still records a guard event).</summary>
    Refused,

    /// <summary>The expected version was stale. Nothing changed.</summary>
    Conflict,

    /// <summary>The move is not in the table, or the task does not exist.</summary>
    Invalid,
}

/// <summary>Result of <see cref="TaskService.TransitionAsync"/>. <see cref="Version"/> is the new version when applied, or the current one on a conflict.</summary>
public sealed record TransitionResult(
    TransitionStatus Status,
    TransitionOutcome Outcome,
    long? Version,
    IReadOnlyList<Guid> UnfinishedBlockers)
{
    public static TransitionResult Applied(long newVersion) =>
        new(TransitionStatus.Applied, TransitionOutcome.Allowed, newVersion, []);

    public static TransitionResult Refused(TransitionOutcome outcome, IReadOnlyList<Guid> unfinishedBlockers) =>
        new(TransitionStatus.Refused, outcome, null, unfinishedBlockers);

    public static TransitionResult Conflict(long currentVersion) =>
        new(TransitionStatus.Conflict, TransitionOutcome.Allowed, currentVersion, []);

    public static TransitionResult Invalid(TransitionOutcome outcome) =>
        new(TransitionStatus.Invalid, outcome, null, []);
}

public enum CreateFromMessageStatus
{
    Created,

    /// <summary>No GC has this message.</summary>
    UnknownMessage,

    /// <summary>The message is in a GC other than the one the pin was made from.</summary>
    OtherGc,

    /// <summary>kanban.pin_permission is owner, and the actor is neither the owner nor the system. Nothing was written.</summary>
    NotAuthorised,
}

/// <summary>Result of <see cref="TaskService.CreateFromMessageAsync"/>. <see cref="TaskId"/> is set only when created.</summary>
public sealed record CreateFromMessageResult(CreateFromMessageStatus Status, Guid? TaskId)
{
    public static CreateFromMessageResult Created(Guid taskId) => new(CreateFromMessageStatus.Created, taskId);

    public static CreateFromMessageResult Refused(CreateFromMessageStatus status) => new(status, null);
}

public enum LinkStatus
{
    /// <summary>The link was inserted.</summary>
    Added,

    /// <summary>The same link was already on the task. Nothing changed.</summary>
    AlreadyPresent,

    /// <summary>No task has this id. Nothing changed.</summary>
    UnknownTask,

    /// <summary>The reference is not valid for its kind, or names no GC. Nothing changed.</summary>
    Refused,
}

public enum LinkRefusalReason
{
    /// <summary>The reference does not have the shape its kind needs (see <see cref="TaskLinkReferences"/>).</summary>
    Malformed,

    /// <summary>A GC link names a GC that does not exist.</summary>
    UnknownGc,
}

/// <summary>Why a link was refused. <see cref="Message"/> is safe to show to the person who sent the link.</summary>
public sealed record LinkRefusal(TaskLinkKind Kind, LinkRefusalReason Reason, string Message);

/// <summary>Result of <see cref="TaskService.AddLinkAsync"/>. <see cref="Refusal"/> is set only for <see cref="LinkStatus.Refused"/>.</summary>
public sealed record AddLinkResult(LinkStatus Status, LinkRefusal? Refusal)
{
    public static AddLinkResult Refuse(LinkRefusal refusal) => new(LinkStatus.Refused, refusal);
}

/// <summary>One card's result from <see cref="TaskService.PrMergedAsync"/>.</summary>
public sealed record PrMergeOutcome(Guid TaskId, TransitionResult Result);

public enum EdgeStatus
{
    Added,
    Removed,
    NotPresent,
    NotFound,
    CrossProject,
    SelfEdge,
    Duplicate,
    Cycle,
    TooManyBlockers,

    /// <summary>The project holds more tasks than <c>kanban.max_tasks_per_project</c>, so the cycle check is not run. Nothing changed.</summary>
    GraphTooLarge,
}

/// <summary>Result of an edge change. <see cref="CyclePath"/> is set for <see cref="EdgeStatus.Cycle"/>.</summary>
public sealed record EdgeResult(EdgeStatus Status, IReadOnlyList<Guid> CyclePath)
{
    public static EdgeResult Of(EdgeStatus status, IReadOnlyList<Guid>? cyclePath = null) => new(status, cyclePath ?? []);
}

namespace Bazaar.RyuseiFuda.Kanban.Data;

/// <summary>Event kinds written to <c>task_events</c>; the list matches the 0012 CHECK constraint (doc 12, Events).</summary>
public static class TaskEventKinds
{
    public const string Created = "task.created";
    public const string Transitioned = "task.transitioned";
    public const string Blocked = "task.blocked";
    public const string Unblocked = "task.unblocked";
    public const string EdgeChanged = "task.edge_changed";
    public const string GuardRefused = "task.guard_refused";
    public const string GateDecided = "task.gate_decided";
    public const string DuePassed = "task.due_passed";
    public const string GateRecorded = "task.gate_recorded";
    public const string ReviewApproved = "task.review_approved";

    /// <summary>Acceptance criteria were added to a task (doc 12, Acceptance contract, PROPOSED).</summary>
    public const string CriteriaAdded = "task.criteria_added";

    /// <summary>A criterion's pass flag was set by the verifier or a named reviewer: <c>{criterion, by, check_run_id}</c>.</summary>
    public const string CriterionPassed = "task.criterion_passed";

    /// <summary>
    /// The notification channel for task-event wake hints (doc 12, WP8). A notification is a hint only: consumers read the event
    /// rows. The store sends it with each appended event, and the Ryusei event listener listens on it.
    /// </summary>
    public const string NotifyChannel = "kanban_event";
}

/// <summary>A row of <c>tasks</c>. <see cref="Version"/> is the optimistic-lock value the next write must match.</summary>
public sealed record TaskRecord(
    Guid Id,
    Guid ProjectId,
    string Title,
    TaskState State,
    Guid? OwnerAgentId,
    TaskGate Gate,
    Guid OriginGcId,
    Guid? OriginMessageId,
    DateTimeOffset? DueAt,
    Guid? ReviewApprovedBy,
    DateTimeOffset? ReviewApprovedAt,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Values for a new task. The caller supplies the id so tests and retries can know it before the insert.
/// <paramref name="ImportJobId"/> is the portability import job that created the task (doc 44 section 8.8), or null.
/// </summary>
public sealed record NewTask(
    Guid Id,
    Guid ProjectId,
    string Title,
    TaskState State,
    Guid? OwnerAgentId,
    TaskGate Gate,
    Guid OriginGcId,
    Guid? OriginMessageId,
    DateTimeOffset? DueAt,
    string? ImportJobId = null);

/// <summary>A link from a task to something outside it (PR, commit, GC, Vault document).</summary>
public sealed record TaskLink(Guid TaskId, TaskLinkKind Kind, string Ref);

/// <summary>An event to append to <c>task_events</c>. The payload is JSON text, stored as jsonb.</summary>
public sealed record NewTaskEvent(Guid TaskId, string Kind, string Actor, string PayloadJson);

/// <summary>A row of <c>task_events</c>. <see cref="Seq"/> is assigned by the database.</summary>
public sealed record TaskEventRecord(
    long Seq,
    Guid TaskId,
    string Kind,
    string Actor,
    string PayloadJson,
    DateTimeOffset At);

/// <summary>One column move read from <c>task_events</c>: the task, the SQL state names it left and entered, and when (doc 12, Events).</summary>
public sealed record TaskTransitionFact(Guid TaskId, string From, string To, DateTimeOffset At);

/// <summary>
/// A bounded read of one column (see <see cref="IKanbanTaskStore.ListByStateAsync"/>). <paramref name="ProjectIds"/> empty means every board.
/// <paramref name="UnownedOnly"/> keeps tasks with no owner; <paramref name="UnblockedOnly"/> keeps tasks whose blockers are all Done or Withdrawn.
/// <paramref name="OldestUpdateFirst"/> orders by last update, otherwise by creation. <paramref name="Limit"/> caps the rows.
/// </summary>
public sealed record TaskStateQuery(
    IReadOnlyCollection<Guid> ProjectIds,
    TaskState State,
    int Limit,
    bool UnownedOnly = false,
    bool UnblockedOnly = false,
    bool OldestUpdateFirst = false);

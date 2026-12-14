namespace Bazaar.RyuseiFuda.Kanban.Data;

/// <summary>One dependent whose blocked status changed in a committed write, for the wait sink after the commit.</summary>
public sealed record KanbanBlockedChange(Guid TaskId, bool Blocked);

/// <summary>A committed task event that gets a GC reason line. <see cref="From"/> is null on creation.</summary>
public sealed record KanbanReasonLine(Guid TaskId, Guid GcId, long EventSeq, string Title, string? From, string To, string? Reason);

/// <summary>What a committed write asks the service to do after the commit: report waits and post reason lines.</summary>
public sealed record KanbanWriteEffects(IReadOnlyList<KanbanBlockedChange> Waits, IReadOnlyList<KanbanReasonLine> ReasonLines)
{
    /// <summary>No follow-up work.</summary>
    public static KanbanWriteEffects None { get; } = new([], []);
}

/// <summary>A store write's result plus the follow-up work for after its commit.</summary>
public sealed record KanbanWrite<T>(T Result, KanbanWriteEffects Effects);

/// <summary>Builds <see cref="KanbanWrite{T}"/> values.</summary>
public static class KanbanWrite
{
    /// <summary>A result with no follow-up work (nothing committed, or nothing to report).</summary>
    public static KanbanWrite<T> Of<T>(T result) => new(result, KanbanWriteEffects.None);
}

/// <summary>
/// The storage of the task service (doc 12), shaped by its work: each write is one method that runs as one transaction with its
/// <c>task_events</c> rows (graph and row locks included), so no caller sees a transaction. The rules (transition table, blocked
/// status, graph checks) stay in this project as pure code that the store calls. Implemented by <c>Bazaar.RyuseiFuda.Postgres</c>.
/// </summary>
public interface IKanbanTaskStore
{
    /// <summary>Reads one task without locking it.</summary>
    Task<TaskRecord?> GetTaskAsync(Guid id, CancellationToken ct);

    /// <summary>A project's tasks, oldest first, no locks.</summary>
    Task<IReadOnlyList<TaskRecord>> ListByProjectAsync(Guid projectId, CancellationToken ct);

    /// <summary>
    /// The tasks in one column across the given boards (empty means every board), filtered and capped in one query, no locks. Work-loop passes
    /// use it instead of a board snapshot plus one read per card.
    /// </summary>
    Task<IReadOnlyList<TaskRecord>> ListByStateAsync(TaskStateQuery query, CancellationToken ct);

    /// <summary>The distinct owners of the tasks in one column across the given boards (empty means every board), no locks. At most one row per agent.</summary>
    Task<IReadOnlyList<Guid>> ListOwnersInStateAsync(IReadOnlyCollection<Guid> projectIds, TaskState state, CancellationToken ct);

    /// <summary>The Backlog, Ready, In progress and Review cards an agent owns, any board, at most <paramref name="limit"/> (oldest update first), no locks.</summary>
    Task<IReadOnlyList<TaskRecord>> ListOpenByOwnerAsync(Guid ownerAgentId, int limit, CancellationToken ct);

    /// <summary>Every blocked-by edge of a project, no locks.</summary>
    Task<IReadOnlyList<TaskEdge>> ListEdgesForProjectAsync(Guid projectId, CancellationToken ct);

    /// <summary>The edges that block <paramref name="blockedId"/>, no locks.</summary>
    Task<IReadOnlyList<TaskEdge>> ListBlockersAsync(Guid blockedId, CancellationToken ct);

    /// <summary>The links of one task, in kind then reference order. Read-only, no locks.</summary>
    Task<IReadOnlyList<TaskLink>> ListLinksAsync(Guid taskId, CancellationToken ct);

    /// <summary>Tasks that carry a link of this kind and reference, oldest first.</summary>
    Task<IReadOnlyList<Guid>> FindTaskIdsByLinkAsync(TaskLinkKind kind, string reference, CancellationToken ct);

    /// <summary>True when a GC row with this id exists (the default <see cref="IGcExistence"/>).</summary>
    Task<bool> GcExistsAsync(Guid gcId, CancellationToken ct);

    /// <summary>The ids of every project that has at least one task, in id order (project health, doc 25).</summary>
    Task<IReadOnlyList<Guid>> ListProjectIdsAsync(CancellationToken ct);

    /// <summary>Column moves of a project's tasks in <c>[fromInclusive, toExclusive)</c>, oldest first (project health, doc 25).</summary>
    Task<IReadOnlyList<TaskTransitionFact>> ListTransitionsAsync(Guid projectId, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct);

    /// <summary>
    /// Moves a task (the work of <see cref="TaskService.TransitionAsync"/>): graph lock, row locks, start guard, rule check, update,
    /// events, dependents' blocked events and auto-ready, one transaction. <paramref name="prMerged"/> is set only by the PR-merge hook.
    /// </summary>
    Task<KanbanWrite<TransitionResult>> TransitionAsync(
        Guid taskId, TaskState target, TaskActor actor, string? reason, long expectedVersion, bool prMerged, TaskServiceOptions options, CancellationToken ct);

    /// <summary>Sets or clears a card's assignee and writes the assignment inbox item in the same transaction.</summary>
    Task<TransitionResult> AssignAsync(Guid taskId, Guid? assigneeAgentId, TaskActor actor, long expectedVersion, CancellationToken ct);

    /// <summary>Withdraws a task under the exclusive graph lock.</summary>
    Task<KanbanWrite<TaskWithdrawalStatus>> WithdrawAsync(Guid taskId, TaskActor actor, string reason, CancellationToken ct);

    /// <summary>Adds a blocked-by edge under the exclusive graph lock, after the cycle, duplicate and cap checks.</summary>
    Task<KanbanWrite<EdgeResult>> AddBlockerAsync(Guid blockedId, Guid blockerId, TaskActor actor, int maxBlockersPerTask, int maxTasksPerProject, CancellationToken ct);

    /// <summary>Removes a blocked-by edge under the exclusive graph lock.</summary>
    Task<KanbanWrite<EdgeResult>> RemoveBlockerAsync(Guid blockedId, Guid blockerId, TaskActor actor, CancellationToken ct);

    /// <summary>Records a gate decision and its event. Authority was checked by the caller against the task's gate.</summary>
    Task<TransitionResult> RecordGateDecisionAsync(Guid taskId, TaskGateOutcome outcome, TaskActor actor, string reference, CancellationToken ct);

    /// <summary>Sets the reviewer-approval flag on a card in Review and writes its event.</summary>
    Task<TransitionResult> RecordReviewApprovalAsync(Guid taskId, TaskActor reviewer, CancellationToken ct);

    /// <summary>Creates a Backlog card from a message, with its GC link and created event.</summary>
    Task<KanbanWrite<CreateFromMessageResult>> CreateFromMessageAsync(
        Guid projectId, Guid gcId, Guid messageId, string title, TaskActor actor, string? importJobId, CancellationToken ct);

    /// <summary>Creates a Backlog card for agent task creation (doc 12, intake, PROPOSED) under the board's intake lock, with its vault_doc link and created event.</summary>
    Task<KanbanWrite<IntakeCreateResult>> CreateIntakeAsync(IntakeCreateRequest request, TaskActor actor, CancellationToken ct);

    /// <summary>
    /// Appends acceptance criteria to a task in Backlog or Ready (doc 12, Acceptance contract, PROPOSED), with a <c>task.criteria_added</c>
    /// event, in one transaction under the task's row lock. The assignee and any non-planner is refused.
    /// </summary>
    Task<AddCriteriaResult> AddCriteriaAsync(Guid taskId, IReadOnlyList<AcceptanceCriterionSpec> criteria, TaskActor actor, CancellationToken ct);

    /// <summary>Every criterion of a project's tasks with its pass flag, by task then position. No locks.</summary>
    Task<IReadOnlyList<AcceptanceCriterion>> ListCriteriaForProjectAsync(Guid projectId, CancellationToken ct);

    /// <summary>A task's criteria with their pass flags, in position order. No locks.</summary>
    Task<IReadOnlyList<AcceptanceCriterion>> ListCriteriaAsync(Guid taskId, CancellationToken ct);

    /// <summary>
    /// Sets one criterion's pass flag and writes its <c>task.criterion_passed</c> event in the same transaction, under the task's row lock.
    /// The system actor needs <paramref name="checkRunId"/>, which must be a recorded pass in <c>check_runs</c>; a reviewer names none.
    /// </summary>
    Task<CriterionPassResult> RecordCriterionPassAsync(Guid taskId, Guid criterionId, TaskActor actor, Guid? checkRunId, CancellationToken ct);

    /// <summary>
    /// The verifier's batch: sets the flag of every unpassed gate criterion of the task, one event each, in one transaction, when
    /// <paramref name="checkRunId"/> is a recorded pass. Returns how many flags it set (0 when nothing was unpassed or the run is not a pass).
    /// </summary>
    Task<int> RecordGatePassesAsync(Guid taskId, Guid checkRunId, CancellationToken ct);

    /// <summary>Locks the task row and inserts one link (the reference was already checked).</summary>
    Task<AddLinkResult> AddLinkAsync(Guid taskId, TaskLinkKind kind, string reference, CancellationToken ct);
}

/// <summary>The storage of the deadline scanner (doc 12, WP11).</summary>
public interface IKanbanDeadlineStore
{
    /// <summary>Up to <paramref name="batchSize"/> task ids that may need a <c>task.due_passed</c> event, oldest due date first.</summary>
    Task<IReadOnlyList<Guid>> ListCandidatesAsync(int batchSize, CancellationToken ct);

    /// <summary>
    /// In one transaction: locks the task row, re-checks that it is still due-passed and not yet announced for that due time, and
    /// appends <c>task.due_passed</c>. Returns whether an event was appended.
    /// </summary>
    Task<bool> EmitDuePassedIfStillDueAsync(Guid taskId, CancellationToken ct);
}

using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.ColumnSeal;
using Npgsql;

namespace Bazaar.RyuseiFuda.Postgres;

/// <summary>
/// The Postgres <see cref="IKanbanTaskStore"/> (doc 12): every transactional write of the task service, with its graph advisory
/// lock, row locks and <c>task_events</c> rows in one transaction. The rules it applies (<see cref="TaskTransitionRules"/>,
/// <see cref="BlockedStatus"/>, <see cref="BlockerGraph"/>) are pure code in <c>Bazaar.RyuseiFuda</c>.
/// <para>
/// Locking: a transition takes the project's graph lock shared, or exclusive when it moves a task to Done (that can auto-ready
/// dependents). Edge changes take it exclusive. Rows are locked after the graph lock, the task first and then its blockers
/// in ascending id order, so the only lock waits are ones that cannot form a cycle.
/// </para>
/// </summary>
public sealed class PgKanbanTaskStore : IKanbanTaskStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly TaskRepository _tasks;
    private readonly TaskEdgeRepository _edges;
    private readonly TaskLinkRepository _links;
    private readonly TaskEventRepository _events;
    private readonly TaskGateRepository _gates;
    private readonly TaskCriteriaRepository _criteria;
    private readonly SqlGcExistence _gcExistence;

    public PgKanbanTaskStore(NpgsqlDataSource dataSource, IColumnSealer sealer)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(sealer);
        _dataSource = dataSource;
        _tasks = new TaskRepository(dataSource);
        _edges = new TaskEdgeRepository(dataSource);
        _links = new TaskLinkRepository(dataSource);
        _events = new TaskEventRepository(dataSource, sealer);
        _gates = new TaskGateRepository(dataSource);
        _criteria = new TaskCriteriaRepository(dataSource, sealer);
        _gcExistence = new SqlGcExistence(dataSource);
    }

    /// <inheritdoc />
    public Task<TaskRecord?> GetTaskAsync(Guid id, CancellationToken ct) => _tasks.GetAsync(id, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskRecord>> ListOpenByOwnerAsync(Guid ownerAgentId, int limit, CancellationToken ct) =>
        _tasks.ListOpenByOwnerAsync(ownerAgentId, limit, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskRecord>> ListByStateAsync(TaskStateQuery query, CancellationToken ct) => _tasks.ListByStateAsync(query, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ListOwnersInStateAsync(IReadOnlyCollection<Guid> projectIds, TaskState state, CancellationToken ct) =>
        _tasks.ListOwnersInStateAsync(projectIds, state, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskRecord>> ListByProjectAsync(Guid projectId, CancellationToken ct) =>
        _tasks.ListByProjectAsync(projectId, null, null, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskEdge>> ListEdgesForProjectAsync(Guid projectId, CancellationToken ct) =>
        _edges.ListForProjectAsync(projectId, null, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskEdge>> ListBlockersAsync(Guid blockedId, CancellationToken ct) =>
        _edges.ListBlockersAsync(blockedId, null, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskLink>> ListLinksAsync(Guid taskId, CancellationToken ct) => _links.ListAsync(taskId, null, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> FindTaskIdsByLinkAsync(TaskLinkKind kind, string reference, CancellationToken ct) =>
        _links.FindTaskIdsAsync(kind, reference, ct);

    /// <inheritdoc />
    public Task<bool> GcExistsAsync(Guid gcId, CancellationToken ct) => _gcExistence.ExistsAsync(gcId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<Guid>> ListProjectIdsAsync(CancellationToken ct) => _tasks.ListProjectIdsAsync(ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<TaskTransitionFact>> ListTransitionsAsync(
        Guid projectId, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct) =>
        _events.ListTransitionsAsync(projectId, fromInclusive, toExclusive, ct);

    /// <inheritdoc />
    public async Task<KanbanWrite<TransitionResult>> TransitionAsync(
        Guid taskId, TaskState target, TaskActor actor, string? reason, long expectedVersion, bool prMerged, TaskServiceOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        var seen = await _tasks.GetAsync(taskId, ct).ConfigureAwait(false);
        if (seen is null)
        {
            return KanbanWrite.Of(TransitionResult.Invalid(TransitionOutcome.UnknownTask));
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockGraphAsync(tx, seen.ProjectId, exclusive: target == TaskState.Done, ct).ConfigureAwait(false);

        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return KanbanWrite.Of(TransitionResult.Invalid(TransitionOutcome.UnknownTask));
        }

        if (task.Version != expectedVersion)
        {
            return KanbanWrite.Of(TransitionResult.Conflict(task.Version));
        }

        var incoming = await _edges.ListBlockersAsync(taskId, tx, ct).ConfigureAwait(false);
        var blockers = await LockRowsAsync(tx, incoming.Select(e => e.BlockerId), ct).ConfigureAwait(false);
        var blockerStates = blockers.ToDictionary(pair => pair.Key, pair => pair.Value.State);

        if (task.State == TaskState.Ready && target == TaskState.InProgress)
        {
            var start = BlockedStatus.CheckStart(taskId, incoming, blockerStates);
            if (!start.Allowed)
            {
                await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.GuardRefused, actor.ToText(),
                    KanbanPayload.Build(("to", KanbanText.ToSql(target)), ("blockers", string.Join(",", start.UnfinishedBlockers)))), ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return KanbanWrite.Of(TransitionResult.Refused(TransitionOutcome.BlockersUnfinished, start.UnfinishedBlockers));
            }
        }

        var links = await _links.ListAsync(taskId, tx, ct).ConfigureAwait(false);
        var gateOutcome = task.Gate == TaskGate.None ? null : await _gates.LatestAsync(taskId, task.Gate, tx, ct).ConfigureAwait(false);
        // The acceptance guard reads the list under the task's row lock, so a pass set a moment later waits for this commit (doc 12, Acceptance contract).
        var (criteriaTotal, criteriaPassed) = task.State == TaskState.Review && target == TaskState.Done
            ? await _criteria.CountAsync(tx, taskId, ct).ConfigureAwait(false)
            : (0, 0);
        var context = new TransitionContext
        {
            CriteriaTotal = criteriaTotal,
            CriteriaPassed = criteriaPassed,
            AcceptanceRequired = options.AcceptanceRequired,
            IsSystem = actor.Kind == TaskActorKind.System,
            IsOwner = actor.Kind == TaskActorKind.Owner,
            IsAgent = actor.Kind == TaskActorKind.Agent,
            IsAssignee = actor.Kind == TaskActorKind.Agent && actor.Id == task.OwnerAgentId,
            IsReviewer = actor.Kind == TaskActorKind.Owner || (actor.Kind == TaskActorKind.Agent && actor.Id != task.OwnerAgentId),
            HasReason = !string.IsNullOrWhiteSpace(reason),
            ReviewLinks = links.Count(l => l.Kind is TaskLinkKind.Pr or TaskLinkKind.Commit),
            MinReviewLinks = options.ReviewMinLinks,
            ReviewerUngatedDone = options.ReviewerUngatedDone,
            Gate = task.Gate,
            // The latest recorded decision for the task's gate decides it (doc 12, WP9). No actor can pass a gate by asserting it.
            GateSatisfied = gateOutcome == TaskGateOutcome.Approved,
            HasPrLink = links.Any(l => l.Kind == TaskLinkKind.Pr),
            // Only the PR-merge hook sets this (see TaskService.PrMergedAsync); a manual move cannot reach Done for a PR card.
            PrMerged = prMerged,
        };

        var outcome = TaskTransitionRules.Evaluate(task.State, target, context);
        if (outcome != TransitionOutcome.Allowed)
        {
            return KanbanWrite.Of(outcome == TransitionOutcome.NotATransition
                ? TransitionResult.Invalid(outcome)
                : TransitionResult.Refused(outcome, []));
        }

        var owner = task.OwnerAgentId;
        if (target == TaskState.InProgress && owner is null && actor.Kind == TaskActorKind.Agent)
        {
            owner = actor.Id;
        }
        else if (task.State == TaskState.InProgress && target == TaskState.Ready)
        {
            // A stalled card handed back by the system has no owner, so Dispatch can offer it (doc 12 "Resume of stalled In progress cards").
            owner = null;
        }

        var graphBefore = await _edges.ListForProjectAsync(seen.ProjectId, tx, ct).ConfigureAwait(false);
        var statesBefore = await StatesAsync(tx, seen.ProjectId, ct).ConfigureAwait(false);
        var statesAfter = new Dictionary<Guid, TaskState>(statesBefore) { [taskId] = target };

        var next = task with { State = target, OwnerAgentId = owner };
        if (!await _tasks.UpdateAsync(tx, next, task.Version, ct).ConfigureAwait(false))
        {
            return KanbanWrite.Of(TransitionResult.Conflict(task.Version));
        }

        // A claim sets the owner to the actor, so the loop guard makes this a no-op; it is here so every owner change goes one way.
        await AssignmentInbox.EnqueueAsync(tx, taskId, task.OwnerAgentId, owner, actor, task.Version + 1, ct).ConfigureAwait(false);
        var transitionSeq = await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.Transitioned, actor.ToText(),
            KanbanPayload.Build(("from", KanbanText.ToSql(task.State)), ("to", KanbanText.ToSql(target)), ("reason", reason))), ct).ConfigureAwait(false);
        var reasonLines = new List<KanbanReasonLine>
        {
            new(taskId, task.OriginGcId, transitionSeq, task.Title, KanbanText.ToSql(task.State), KanbanText.ToSql(target), reason),
        };

        var dependents = graphBefore.Where(e => e.BlockerId == taskId).Select(e => e.BlockedId);
        var waits = await EmitBlockedChangesAsync(tx, dependents, graphBefore, graphBefore, statesBefore, statesAfter, actor, ct).ConfigureAwait(false);

        if (target == TaskState.Done && options.AutoReady)
        {
            foreach (var dependentId in BlockedStatus.DependentsBecomingReady(taskId, graphBefore, statesAfter, autoReadyEnabled: true))
            {
                var dependent = await _tasks.GetForUpdateAsync(tx, dependentId, ct).ConfigureAwait(false);
                if (dependent is null || dependent.State != TaskState.Backlog)
                {
                    continue;
                }

                await _tasks.UpdateAsync(tx, dependent with { State = TaskState.Ready }, dependent.Version, ct).ConfigureAwait(false);
                var readySeq = await _events.AppendAsync(tx, new NewTaskEvent(dependentId, TaskEventKinds.Transitioned, TaskActor.SystemActor.ToText(),
                    KanbanPayload.Build(("from", "backlog"), ("to", "ready"), ("reason", "auto-ready: blockers done"))), ct).ConfigureAwait(false);
                reasonLines.Add(new KanbanReasonLine(dependentId, dependent.OriginGcId, readySeq, dependent.Title, "backlog", "ready", "auto-ready: blockers done"));
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new KanbanWrite<TransitionResult>(TransitionResult.Applied(task.Version + 1), new KanbanWriteEffects(waits, reasonLines));
    }

    /// <inheritdoc />
    public async Task<TransitionResult> AssignAsync(Guid taskId, Guid? assigneeAgentId, TaskActor actor, long expectedVersion, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return TransitionResult.Invalid(TransitionOutcome.UnknownTask);
        }

        if (!await MayAssignAsync(tx, task, assigneeAgentId, actor, ct).ConfigureAwait(false))
        {
            return TransitionResult.Refused(TransitionOutcome.NotAuthorised, []);
        }

        if (task.Version != expectedVersion)
        {
            return TransitionResult.Conflict(task.Version);
        }

        if (task.OwnerAgentId == assigneeAgentId)
        {
            return TransitionResult.Refused(TransitionOutcome.NotATransition, []);
        }

        if (!await _tasks.UpdateAsync(tx, task with { OwnerAgentId = assigneeAgentId }, task.Version, ct).ConfigureAwait(false))
        {
            return TransitionResult.Conflict(task.Version);
        }

        await AssignmentInbox.EnqueueAsync(tx, taskId, task.OwnerAgentId, assigneeAgentId, actor, task.Version + 1, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return TransitionResult.Applied(task.Version + 1);
    }

    private static async Task<bool> MayAssignAsync(NpgsqlTransaction tx, TaskRecord task, Guid? assignee, TaskActor actor, CancellationToken ct)
    {
        switch (actor.Kind)
        {
            case TaskActorKind.Owner:
            case TaskActorKind.System:
                return true;
            case TaskActorKind.Agent when assignee != actor.Id:
                await using (var cmd = new NpgsqlCommand(
                    "SELECT 1 FROM gc_member WHERE gc_id = @gc AND principal_id = @p AND left_seq IS NULL", tx.Connection, tx))
                {
                    cmd.Parameters.AddWithValue("gc", task.OriginGcId);
                    cmd.Parameters.AddWithValue("p", actor.Id);
                    return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
                }

            default:
                return false;
        }
    }

    /// <inheritdoc />
    public async Task<KanbanWrite<TaskWithdrawalStatus>> WithdrawAsync(Guid taskId, TaskActor actor, string reason, CancellationToken ct)
    {
        var seen = await _tasks.GetAsync(taskId, ct).ConfigureAwait(false);
        if (seen is null)
        {
            return KanbanWrite.Of(TaskWithdrawalStatus.UnknownTask);
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockGraphAsync(tx, seen.ProjectId, exclusive: true, ct).ConfigureAwait(false);

        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return KanbanWrite.Of(TaskWithdrawalStatus.UnknownTask);
        }

        var outcome = TaskTransitionRules.EvaluateWithdrawal(task.State, new TransitionContext
        {
            IsSystem = actor.Kind == TaskActorKind.System,
            IsOwner = actor.Kind == TaskActorKind.Owner,
            IsAgent = actor.Kind == TaskActorKind.Agent,
            HasReason = !string.IsNullOrWhiteSpace(reason),
        });
        if (outcome != TransitionOutcome.Allowed)
        {
            return KanbanWrite.Of(task.State == TaskState.Withdrawn ? TaskWithdrawalStatus.AlreadyWithdrawn
                : outcome == TransitionOutcome.MissingReason ? TaskWithdrawalStatus.MissingReason
                : TaskWithdrawalStatus.NotAuthorised);
        }

        var graph = await _edges.ListForProjectAsync(seen.ProjectId, tx, ct).ConfigureAwait(false);
        var statesBefore = await StatesAsync(tx, seen.ProjectId, ct).ConfigureAwait(false);
        var statesAfter = new Dictionary<Guid, TaskState>(statesBefore) { [taskId] = TaskState.Withdrawn };

        if (!await _tasks.UpdateAsync(tx, task with { State = TaskState.Withdrawn }, task.Version, ct).ConfigureAwait(false))
        {
            // Cannot happen under the row lock; refuse rather than report a withdrawal that did not happen.
            return KanbanWrite.Of(TaskWithdrawalStatus.NotAuthorised);
        }

        var seq = await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.Transitioned, actor.ToText(),
            KanbanPayload.Build(("from", KanbanText.ToSql(task.State)), ("to", KanbanText.ToSql(TaskState.Withdrawn)), ("reason", reason))), ct).ConfigureAwait(false);
        var dependents = graph.Where(e => e.BlockerId == taskId).Select(e => e.BlockedId);
        var waits = await EmitBlockedChangesAsync(tx, dependents, graph, graph, statesBefore, statesAfter, actor, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        return new KanbanWrite<TaskWithdrawalStatus>(
            TaskWithdrawalStatus.Withdrawn,
            new KanbanWriteEffects(
                waits,
                [new KanbanReasonLine(taskId, task.OriginGcId, seq, task.Title, KanbanText.ToSql(task.State), KanbanText.ToSql(TaskState.Withdrawn), reason)]));
    }

    /// <inheritdoc />
    public async Task<KanbanWrite<EdgeResult>> AddBlockerAsync(Guid blockedId, Guid blockerId, TaskActor actor, int maxBlockersPerTask, int maxTasksPerProject, CancellationToken ct)
    {
        var blocked = await _tasks.GetAsync(blockedId, ct).ConfigureAwait(false);
        var blocker = await _tasks.GetAsync(blockerId, ct).ConfigureAwait(false);
        if (blocked is null || blocker is null)
        {
            return KanbanWrite.Of(EdgeResult.Of(EdgeStatus.NotFound));
        }

        if (blocked.ProjectId != blocker.ProjectId)
        {
            return KanbanWrite.Of(EdgeResult.Of(EdgeStatus.CrossProject));
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockGraphAsync(tx, blocked.ProjectId, exclusive: true, ct).ConfigureAwait(false);
        await LockRowsAsync(tx, [blockedId, blockerId], ct).ConfigureAwait(false);

        // kanban.max_tasks_per_project bounds the cycle check (doc 12, Limits): a project graph above the bound gets no new edge.
        var statesBefore = await StatesAsync(tx, blocked.ProjectId, ct).ConfigureAwait(false);
        if (statesBefore.Count > maxTasksPerProject)
        {
            return KanbanWrite.Of(EdgeResult.Of(EdgeStatus.GraphTooLarge));
        }

        var graphBefore = await _edges.ListForProjectAsync(blocked.ProjectId, tx, ct).ConfigureAwait(false);
        var candidate = new TaskEdge(blockerId, blockedId);
        var check = BlockerGraph.CheckNewEdge(graphBefore, candidate, maxBlockersPerTask);
        if (check.Outcome != EdgeCheckOutcome.Allowed)
        {
            return KanbanWrite.Of(EdgeResult.Of(check.Outcome switch
            {
                EdgeCheckOutcome.SelfEdge => EdgeStatus.SelfEdge,
                EdgeCheckOutcome.Duplicate => EdgeStatus.Duplicate,
                EdgeCheckOutcome.Cycle => EdgeStatus.Cycle,
                _ => EdgeStatus.TooManyBlockers,
            }, check.CyclePath));
        }

        await _edges.InsertAsync(tx, candidate, actor.Id, ct).ConfigureAwait(false);
        var graphAfter = graphBefore.Append(candidate).ToList();
        await _events.AppendAsync(tx, new NewTaskEvent(blockedId, TaskEventKinds.EdgeChanged, actor.ToText(),
            KanbanPayload.Build(("action", "added"), ("blocker", blockerId.ToString("D")))), ct).ConfigureAwait(false);
        var waits = await EmitBlockedChangesAsync(tx, [blockedId], graphBefore, graphAfter, statesBefore, statesBefore, actor, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new KanbanWrite<EdgeResult>(EdgeResult.Of(EdgeStatus.Added), new KanbanWriteEffects(waits, []));
    }

    /// <inheritdoc />
    public async Task<KanbanWrite<EdgeResult>> RemoveBlockerAsync(Guid blockedId, Guid blockerId, TaskActor actor, CancellationToken ct)
    {
        var blocked = await _tasks.GetAsync(blockedId, ct).ConfigureAwait(false);
        if (blocked is null)
        {
            return KanbanWrite.Of(EdgeResult.Of(EdgeStatus.NotFound));
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockGraphAsync(tx, blocked.ProjectId, exclusive: true, ct).ConfigureAwait(false);
        await LockRowsAsync(tx, [blockedId, blockerId], ct).ConfigureAwait(false);

        var candidate = new TaskEdge(blockerId, blockedId);
        var graphBefore = await _edges.ListForProjectAsync(blocked.ProjectId, tx, ct).ConfigureAwait(false);
        if (!graphBefore.Contains(candidate))
        {
            return KanbanWrite.Of(EdgeResult.Of(EdgeStatus.NotPresent));
        }

        var statesBefore = await StatesAsync(tx, blocked.ProjectId, ct).ConfigureAwait(false);
        await _edges.DeleteAsync(tx, candidate, ct).ConfigureAwait(false);
        var graphAfter = graphBefore.Where(e => e != candidate).ToList();
        await _events.AppendAsync(tx, new NewTaskEvent(blockedId, TaskEventKinds.EdgeChanged, actor.ToText(),
            KanbanPayload.Build(("action", "removed"), ("blocker", blockerId.ToString("D")))), ct).ConfigureAwait(false);
        var waits = await EmitBlockedChangesAsync(tx, [blockedId], graphBefore, graphAfter, statesBefore, statesBefore, actor, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new KanbanWrite<EdgeResult>(EdgeResult.Of(EdgeStatus.Removed), new KanbanWriteEffects(waits, []));
    }

    /// <inheritdoc />
    public async Task<TransitionResult> RecordGateDecisionAsync(Guid taskId, TaskGateOutcome outcome, TaskActor actor, string reference, CancellationToken ct)
    {
        var seen = await _tasks.GetAsync(taskId, ct).ConfigureAwait(false);
        if (seen is null)
        {
            return TransitionResult.Invalid(TransitionOutcome.UnknownTask);
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockGraphAsync(tx, seen.ProjectId, exclusive: false, ct).ConfigureAwait(false);
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return TransitionResult.Invalid(TransitionOutcome.UnknownTask);
        }

        await _gates.InsertAsync(tx, taskId, task.Gate, outcome, actor.Id, reference, ct).ConfigureAwait(false);
        await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.GateRecorded, actor.ToText(),
            KanbanPayload.Build(("gate", KanbanText.ToSql(task.Gate)), ("outcome", KanbanText.ToSql(outcome)), ("reference", reference))), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return TransitionResult.Applied(task.Version);
    }

    /// <inheritdoc />
    public async Task<TransitionResult> RecordReviewApprovalAsync(Guid taskId, TaskActor reviewer, CancellationToken ct)
    {
        var seen = await _tasks.GetAsync(taskId, ct).ConfigureAwait(false);
        if (seen is null)
        {
            return TransitionResult.Invalid(TransitionOutcome.UnknownTask);
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockGraphAsync(tx, seen.ProjectId, exclusive: false, ct).ConfigureAwait(false);
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return TransitionResult.Invalid(TransitionOutcome.UnknownTask);
        }

        if (task.State != TaskState.Review)
        {
            return TransitionResult.Invalid(TransitionOutcome.NotATransition);
        }

        var isReviewer = reviewer.Kind == TaskActorKind.Owner
            || (reviewer.Kind == TaskActorKind.Agent && reviewer.Id != task.OwnerAgentId);
        if (!isReviewer)
        {
            return TransitionResult.Refused(TransitionOutcome.NotAuthorised, []);
        }

        var approvedAt = DateTimeOffset.UtcNow;
        if (!await _tasks.UpdateAsync(tx, task with { ReviewApprovedBy = reviewer.Id, ReviewApprovedAt = approvedAt }, task.Version, ct).ConfigureAwait(false))
        {
            return TransitionResult.Conflict(task.Version);
        }

        await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.ReviewApproved, reviewer.ToText(),
            KanbanPayload.Build(("approved_at", approvedAt.ToString("O")))), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return TransitionResult.Applied(task.Version + 1);
    }

    /// <inheritdoc />
    public async Task<AddCriteriaResult> AddCriteriaAsync(Guid taskId, IReadOnlyList<AcceptanceCriterionSpec> criteria, TaskActor actor, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return AddCriteriaResult.Of(AddCriteriaStatus.UnknownTask);
        }

        // The planner or owner writes the list; the assignee never does.
        if (actor.Kind == TaskActorKind.Agent && actor.Id == task.OwnerAgentId)
        {
            return AddCriteriaResult.Of(AddCriteriaStatus.NotAuthorised);
        }

        if (task.State is not (TaskState.Backlog or TaskState.Ready))
        {
            return AddCriteriaResult.Of(AddCriteriaStatus.WorkStarted);
        }

        var (existing, _) = await _criteria.CountAsync(tx, taskId, ct).ConfigureAwait(false);
        if (existing + criteria.Count > AcceptanceLimits.MaxCriteriaPerTask)
        {
            return AddCriteriaResult.Of(AddCriteriaStatus.TooMany);
        }

        var position = await _criteria.NextPositionAsync(tx, taskId, ct).ConfigureAwait(false);
        var ids = new List<Guid>(criteria.Count);
        foreach (var spec in criteria)
        {
            ids.Add(await _criteria.InsertAsync(tx, taskId, position++, spec, actor.ToText(), ct).ConfigureAwait(false));
        }

        await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.CriteriaAdded, actor.ToText(),
            KanbanPayload.Build(("count", ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("criteria", string.Join(",", ids.Select(id => id.ToString("D")))))), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new AddCriteriaResult(AddCriteriaStatus.Added, ids);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AcceptanceCriterion>> ListCriteriaForProjectAsync(Guid projectId, CancellationToken ct) => _criteria.ListForProjectAsync(projectId, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<AcceptanceCriterion>> ListCriteriaAsync(Guid taskId, CancellationToken ct) => _criteria.ListAsync(taskId, null, ct);

    /// <inheritdoc />
    public async Task<CriterionPassResult> RecordCriterionPassAsync(Guid taskId, Guid criterionId, TaskActor actor, Guid? checkRunId, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return new CriterionPassResult(CriterionPassStatus.UnknownCriterion);
        }

        var criterion = (await _criteria.ListAsync(taskId, tx, ct).ConfigureAwait(false)).FirstOrDefault(c => c.Id == criterionId);
        if (criterion is null)
        {
            return new CriterionPassResult(CriterionPassStatus.UnknownCriterion);
        }

        // Only the server verifier (the system actor) or a named reviewer sets a pass. A named reviewer is the owner, or the agent the
        // review approval recorded, and never the assignee. An agent's own word never counts.
        var authorised = actor.Kind switch
        {
            TaskActorKind.System => true,
            TaskActorKind.Owner => true,
            _ => actor.Id != task.OwnerAgentId && task.ReviewApprovedBy == actor.Id,
        };
        if (!authorised)
        {
            return new CriterionPassResult(CriterionPassStatus.NotAuthorised);
        }

        if (criterion.Passes)
        {
            return new CriterionPassResult(CriterionPassStatus.AlreadyPassed);
        }

        if (task.State is not (TaskState.InProgress or TaskState.Review))
        {
            return new CriterionPassResult(CriterionPassStatus.TaskNotActive);
        }

        Guid? backing = null;
        if (actor.Kind == TaskActorKind.System)
        {
            if (checkRunId is not { } run || !await _criteria.IsRecordedPassAsync(tx, run, ct).ConfigureAwait(false))
            {
                return new CriterionPassResult(CriterionPassStatus.CheckRunNotPassing);
            }

            backing = run;
        }

        await WritePassAsync(tx, taskId, criterionId, actor, backing, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new CriterionPassResult(CriterionPassStatus.Passed);
    }

    /// <inheritdoc />
    public async Task<int> RecordGatePassesAsync(Guid taskId, Guid checkRunId, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null || task.State is not (TaskState.InProgress or TaskState.Review))
        {
            return 0;
        }

        var open = (await _criteria.ListAsync(taskId, tx, ct).ConfigureAwait(false))
            .Where(c => !c.Passes && c.VerifiedBy == AcceptanceVerifier.Gate).ToList();
        if (open.Count == 0 || !await _criteria.IsRecordedPassAsync(tx, checkRunId, ct).ConfigureAwait(false))
        {
            return 0;
        }

        foreach (var criterion in open)
        {
            await WritePassAsync(tx, taskId, criterion.Id, TaskActor.SystemActor, checkRunId, ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return open.Count;
    }

    /// <summary>Inserts the pass row and its <c>task.criterion_passed</c> event; the caller commits, so both or neither exist.</summary>
    private async Task WritePassAsync(NpgsqlTransaction tx, Guid taskId, Guid criterionId, TaskActor actor, Guid? checkRunId, CancellationToken ct)
    {
        await _criteria.InsertPassAsync(tx, taskId, criterionId, actor.ToText(), checkRunId, ct).ConfigureAwait(false);
        await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.CriterionPassed, actor.ToText(),
            KanbanPayload.Build(("criterion", criterionId.ToString("D")), ("by", actor.ToText()), ("check_run_id", checkRunId?.ToString("D")))), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<KanbanWrite<CreateFromMessageResult>> CreateFromMessageAsync(
        Guid projectId, Guid gcId, Guid messageId, string title, TaskActor actor, string? importJobId, CancellationToken ct)
    {
        var messageGcs = await _tasks.FindMessageGcIdsAsync(messageId, ct).ConfigureAwait(false);
        if (messageGcs.Count == 0)
        {
            return KanbanWrite.Of(CreateFromMessageResult.Refused(CreateFromMessageStatus.UnknownMessage));
        }

        if (!messageGcs.Contains(gcId))
        {
            return KanbanWrite.Of(CreateFromMessageResult.Refused(CreateFromMessageStatus.OtherGc));
        }

        var taskId = Guid.CreateVersion7();
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await _tasks.InsertAsync(tx, new NewTask(taskId, projectId, title, TaskState.Backlog, null, TaskGate.None, gcId, messageId, null, importJobId), ct)
            .ConfigureAwait(false);
        await _links.InsertAsync(tx, new TaskLink(taskId, TaskLinkKind.Gc, messageId.ToString("D")), ct).ConfigureAwait(false);
        var seq = await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.Created, actor.ToText(),
            KanbanPayload.Build(("to", KanbanText.ToSql(TaskState.Backlog)), ("title", title), ("message_id", messageId.ToString("D")))), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        return new KanbanWrite<CreateFromMessageResult>(
            CreateFromMessageResult.Created(taskId),
            new KanbanWriteEffects([], [new KanbanReasonLine(taskId, gcId, seq, title, null, KanbanText.ToSql(TaskState.Backlog), "pinned from message")]));
    }

    /// <inheritdoc />
    public async Task<KanbanWrite<IntakeCreateResult>> CreateIntakeAsync(IntakeCreateRequest request, TaskActor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await _gcExistence.ExistsAsync(request.OriginGcId, ct).ConfigureAwait(false))
        {
            return KanbanWrite.Of(new IntakeCreateResult(IntakeCreateStatus.UnknownGc, null, 0));
        }

        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        // One lock per board, so two concurrent creations cannot both pass a cap or both miss a duplicate.
        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("key", "kanban.intake:" + request.ProjectId.ToString("D"));
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var dup = new NpgsqlCommand("""
            SELECT t.id, t.version FROM tasks t
            WHERE t.project_id = @project AND t.state NOT IN ('done', 'withdrawn')
              AND lower(regexp_replace(btrim(t.title), '\s+', ' ', 'g')) = @title
              AND (@objective::text IS NULL OR EXISTS (SELECT 1 FROM task_links l WHERE l.task_id = t.id AND l.kind = 'vault_doc' AND l.ref = @objective))
            ORDER BY t.created_at, t.id LIMIT 1
            """, conn, tx))
        {
            dup.Parameters.AddWithValue("project", request.ProjectId);
            dup.Parameters.AddWithValue("title", System.Text.RegularExpressions.Regex.Replace(request.Title.Trim(), @"\s+", " ").ToLowerInvariant());
            dup.Parameters.AddWithValue("objective", NpgsqlTypes.NpgsqlDbType.Text, (object?)request.ObjectivePath ?? DBNull.Value);
            await using var reader = await dup.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return KanbanWrite.Of(new IntakeCreateResult(IntakeCreateStatus.Duplicate, reader.GetGuid(0), reader.GetInt64(1)));
            }
        }

        // Open agent-created cards: the created event's actor column is plain text (the payload is sealed).
        const string openAgentCards = """
            SELECT count(*) FROM tasks t
            WHERE t.project_id = @project AND t.state IN ('backlog', 'ready', 'in_progress')
              AND EXISTS (SELECT 1 FROM task_events e WHERE e.task_id = t.id AND e.kind = 'task.created' AND e.actor LIKE 'agent:%')
            """;
        await using (var perProject = new NpgsqlCommand(openAgentCards, conn, tx))
        {
            perProject.Parameters.AddWithValue("project", request.ProjectId);
            if (Convert.ToInt64(await perProject.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) >= request.MaxOpenPerProject)
            {
                return KanbanWrite.Of(new IntakeCreateResult(IntakeCreateStatus.ProjectCap, null, 0));
            }
        }

        if (request.ObjectivePath is { } objective)
        {
            await using var perObjective = new NpgsqlCommand(openAgentCards + " AND EXISTS (SELECT 1 FROM task_links l WHERE l.task_id = t.id AND l.kind = 'vault_doc' AND l.ref = @objective)", conn, tx);
            perObjective.Parameters.AddWithValue("project", request.ProjectId);
            perObjective.Parameters.AddWithValue("objective", objective);
            if (Convert.ToInt64(await perObjective.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) >= request.MaxOpenPerObjective)
            {
                return KanbanWrite.Of(new IntakeCreateResult(IntakeCreateStatus.ObjectiveCap, null, 0));
            }
        }

        var taskId = Guid.CreateVersion7();
        await _tasks.InsertAsync(tx, new NewTask(taskId, request.ProjectId, request.Title, TaskState.Backlog, null, TaskGate.None, request.OriginGcId, null, null), ct).ConfigureAwait(false);
        if (request.ObjectivePath is { } path)
        {
            await _links.InsertAsync(tx, new TaskLink(taskId, TaskLinkKind.VaultDoc, path), ct).ConfigureAwait(false);
        }

        var seq = await _events.AppendAsync(tx, new NewTaskEvent(taskId, TaskEventKinds.Created, actor.ToText(),
            KanbanPayload.Build(("to", KanbanText.ToSql(TaskState.Backlog)), ("title", request.Title), ("via", "intake"), ("objective", request.ObjectivePath))), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        var created = await _tasks.GetAsync(taskId, ct).ConfigureAwait(false);
        return new KanbanWrite<IntakeCreateResult>(
            new IntakeCreateResult(IntakeCreateStatus.Created, taskId, created?.Version ?? 1),
            new KanbanWriteEffects([], [new KanbanReasonLine(taskId, request.OriginGcId, seq, request.Title, null, KanbanText.ToSql(TaskState.Backlog),
                request.ObjectivePath is null ? "created by an agent" : "created by an agent for " + request.ObjectivePath)]));
    }

    /// <inheritdoc />
    public async Task<AddLinkResult> AddLinkAsync(Guid taskId, TaskLinkKind kind, string reference, CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        // Locking the task row serialises the link with transitions that read the links (the In progress to Review rule).
        var task = await _tasks.GetForUpdateAsync(tx, taskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return new AddLinkResult(LinkStatus.UnknownTask, null);
        }

        var inserted = await _links.InsertAsync(tx, new TaskLink(taskId, kind, reference), ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new AddLinkResult(inserted ? LinkStatus.Added : LinkStatus.AlreadyPresent, null);
    }

    private static async Task LockGraphAsync(NpgsqlTransaction tx, Guid projectId, bool exclusive, CancellationToken ct)
    {
        var function = exclusive ? "pg_advisory_xact_lock" : "pg_advisory_xact_lock_shared";
        await using var cmd = new NpgsqlCommand($"SELECT {function}(hashtextextended(@key, 0))", tx.Connection, tx);
        cmd.Parameters.AddWithValue("key", "kanban.graph:" + projectId.ToString("D"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Locks the given rows in ascending id order and returns them. Missing ids are left out.</summary>
    private async Task<Dictionary<Guid, TaskRecord>> LockRowsAsync(NpgsqlTransaction tx, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var locked = new Dictionary<Guid, TaskRecord>();
        foreach (var id in ids.Distinct().Order())
        {
            if (await _tasks.GetForUpdateAsync(tx, id, ct).ConfigureAwait(false) is { } row)
            {
                locked[id] = row;
            }
        }

        return locked;
    }

    private async Task<Dictionary<Guid, TaskState>> StatesAsync(NpgsqlTransaction tx, Guid projectId, CancellationToken ct) =>
        (await _tasks.ListByProjectAsync(projectId, null, tx, ct).ConfigureAwait(false)).ToDictionary(t => t.Id, t => t.State);

    /// <summary>Writes task.blocked or task.unblocked for each dependent whose blocked status changed, and returns those changes.</summary>
    private async Task<List<KanbanBlockedChange>> EmitBlockedChangesAsync(
        NpgsqlTransaction tx,
        IEnumerable<Guid> dependents,
        IReadOnlyList<TaskEdge> graphBefore,
        IReadOnlyList<TaskEdge> graphAfter,
        IReadOnlyDictionary<Guid, TaskState> statesBefore,
        IReadOnlyDictionary<Guid, TaskState> statesAfter,
        TaskActor actor,
        CancellationToken ct)
    {
        var changes = new List<KanbanBlockedChange>();
        foreach (var dependent in dependents.Distinct().Order())
        {
            var wasBlocked = BlockedStatus.IsBlocked(dependent, graphBefore, statesBefore);
            var isBlocked = BlockedStatus.IsBlocked(dependent, graphAfter, statesAfter);
            if (wasBlocked == isBlocked)
            {
                continue;
            }

            await _events.AppendAsync(tx, new NewTaskEvent(
                dependent,
                isBlocked ? TaskEventKinds.Blocked : TaskEventKinds.Unblocked,
                actor.ToText(),
                "{}"), ct).ConfigureAwait(false);
            changes.Add(new KanbanBlockedChange(dependent, isBlocked));
        }

        return changes;
    }
}

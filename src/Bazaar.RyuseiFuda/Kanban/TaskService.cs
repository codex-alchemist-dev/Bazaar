using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Kanban;
using Bazaar.RyuseiFuda.Kanban.Data;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Presence.Sources.Abstractions;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>
/// The only writer of task state, edges and gates (doc 12). Each change runs in one transaction with its
/// <c>task_events</c> rows, so an event exists only when its change committed.
/// <para>
/// This class holds what needs no database: argument and authority shape checks, the PR-merge rule, link shape checks, the board
/// snapshot, and the work after a commit (wait reports and GC reason lines). Each transactional write is one method of
/// <see cref="IKanbanTaskStore"/>, which owns the locking: a transition takes the project's graph lock shared, or exclusive when it
/// moves a task to Done (that can auto-ready dependents); edge changes take it exclusive; rows are locked after the graph lock, the
/// task first and then its blockers in ascending id order, so the only lock waits are ones that cannot form a cycle.
/// </para>
/// </summary>
public sealed class TaskService : IKanbanTaskWithdrawal, IAcceptanceVerdictSink, ITaskIntake, IAgentCardReader
{
    private readonly IKanbanTaskStore _store;
    private readonly TaskServiceOptions _options;
    private readonly ITaskPolicySource? _policy;
    private readonly IGcLogWriter? _gcLog;
    private readonly IGcExistence _gcExistence;
    private readonly IKanbanWaitSink? _waitSink;
    private readonly Action<Exception>? _onWaitSinkFailure;
    private readonly IReadOnlyList<IKanbanChangeObserver> _changeObservers;
    private readonly IReadOnlyList<IKanbanTransitionObserver> _transitionObservers;
    private readonly TimeProvider _time;
    private readonly IAssignAnnouncer? _assignAnnouncer;

    /// <summary>
    /// Creates the service. <paramref name="gcLog"/> carries the reason lines (doc 12, WP6): without it, transitions and
    /// pins still work and post nothing to a GC. <paramref name="gcExistence"/> is how GC links are checked; null asks the store
    /// (the <c>gc</c> table). <paramref name="waitSink"/> is optional: with it, a card an agent holds that becomes blocked on an unmet
    /// prerequisite, or is freed, is reported after the change commits (doc 12, doc 23). A sink failure never fails the change and goes to
    /// <paramref name="onWaitSinkFailure"/>. <paramref name="changeObservers"/> hear about every committed card write on the board's project, under the same best-effort rule.
    /// <paramref name="transitionObservers"/> hear about every committed transition after its reason line is written, under the same best-effort rule (doc 12, "Forge steps in the card's chat").
    /// <paramref name="policy"/> supplies the settings for the task's project on each call (doc 12, Settings). Without it, <paramref name="options"/> applies to every project.
    /// </summary>
    public TaskService(
        IKanbanTaskStore store,
        TaskServiceOptions? options = null,
        IGcLogWriter? gcLog = null,
        IGcExistence? gcExistence = null,
        IKanbanWaitSink? waitSink = null,
        Action<Exception>? onWaitSinkFailure = null,
        TimeProvider? time = null,
        IEnumerable<IKanbanChangeObserver>? changeObservers = null,
        ITaskPolicySource? policy = null,
        IAssignAnnouncer? assignAnnouncer = null,
        IEnumerable<IKanbanTransitionObserver>? transitionObservers = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _gcLog = gcLog;
        _options = options ?? new TaskServiceOptions();
        _policy = policy;
        _gcExistence = gcExistence ?? new StoreGcExistence(store);
        _waitSink = waitSink;
        _onWaitSinkFailure = onWaitSinkFailure;
        _time = time ?? TimeProvider.System;
        _changeObservers = changeObservers is null ? [] : [.. changeObservers];
        _assignAnnouncer = assignAnnouncer;
        _transitionObservers = transitionObservers is null ? [] : [.. transitionObservers];
    }

    /// <summary>
    /// Moves a task to <paramref name="to"/> if <paramref name="expectedVersion"/> still matches, the table allows the move
    /// for this actor, and no blocker is unfinished when starting work. A refused start is recorded as a
    /// <c>task.guard_refused</c> event and changes nothing else.
    /// </summary>
    public Task<TransitionResult> TransitionAsync(
        Guid taskId, TaskState to, TaskActor actor, string? reason, long expectedVersion, CancellationToken ct = default) =>
        TransitionCoreAsync(taskId, to, actor, reason, expectedVersion, prMerged: false, ct);

    /// <summary>The transition path shared by <see cref="TransitionAsync"/> and the PR-merge hook (WP12).</summary>
    private async Task<TransitionResult> TransitionCoreAsync(
        Guid taskId, TaskState to, TaskActor actor, string? reason, long expectedVersion, bool prMerged, CancellationToken ct)
    {
        // Only the PR-merge hook (WP12) may say a PR is merged; a caller's word is not enough.
        if (prMerged && actor.Kind != TaskActorKind.System)
        {
            throw new ArgumentException("A merged-PR move must come from the system actor.", nameof(actor));
        }

        // A NUL cannot be stored in a text or jsonb column; refuse it here so every caller (tool, board, hook) is covered.
        if (reason is not null && reason.Contains('\0', StringComparison.Ordinal))
        {
            return TransitionResult.Invalid(TransitionOutcome.InvalidReason);
        }

        var options = await OptionsForTaskAsync(taskId, ct).ConfigureAwait(false);
        var write = await _store.TransitionAsync(taskId, to, actor, reason, expectedVersion, prMerged, options, ct).ConfigureAwait(false);
        var result = await FinishAsync(write, actor, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Runs the after-commit work of a write (wait reports, then GC reason lines) and returns its result.</summary>
    private async Task<T> FinishAsync<T>(KanbanWrite<T> write, TaskActor actor, CancellationToken ct)
    {
        await ReportWaitsAsync(write.Effects.Waits, ct).ConfigureAwait(false);
        await PostReasonLinesAsync(write.Effects.ReasonLines, actor, ct).ConfigureAwait(false);
        return write.Result;
    }

    /// <summary>
    /// Sets or clears a card's assignee (<paramref name="assigneeAgentId"/> null clears it) if <paramref name="expectedVersion"/>
    /// still matches. When the assignee changes to an agent other than the actor, one <c>assignment</c> inbox item is written in the
    /// same transaction so the wake loop wakes it (doc 12, "Assignment wake" [PROPOSED]). Assigning the current assignee again
    /// changes nothing and returns <see cref="TransitionStatus.Refused"/> with <see cref="TransitionOutcome.NotATransition"/>.
    /// Authority (doc 12, "Assign authority and command" [PROPOSED]): the owner and the system actor may assign any card; an agent
    /// may assign only while it is a member of the card's origin GC, and not to itself (it claims instead). Anyone else is
    /// <see cref="TransitionOutcome.NotAuthorised"/>, checked before the version.
    /// </summary>
    public Task<TransitionResult> AssignAsync(
        Guid taskId, Guid? assigneeAgentId, TaskActor actor, long expectedVersion, CancellationToken ct = default) =>
        AssignAsync(taskId, assigneeAgentId, actor, expectedVersion, AssignOptions.Default, ct);

    /// <summary>
    /// <see cref="AssignAsync(Guid, Guid?, TaskActor, long, CancellationToken)"/> with <paramref name="options"/>. When the change gives the
    /// card to an agent and <see cref="AssignOptions.Announce"/> is true, one visible line is posted in the card's origin GC after the commit,
    /// mentioning the agent (doc 12, "Visible assignment line" [PROPOSED]); the line never fails the assignment.
    /// </summary>
    public async Task<TransitionResult> AssignAsync(
        Guid taskId, Guid? assigneeAgentId, TaskActor actor, long expectedVersion, AssignOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = await _store.AssignAsync(taskId, assigneeAgentId, actor, expectedVersion, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        if (result.Status == TransitionStatus.Applied && options.Announce && assigneeAgentId is { } agent && _assignAnnouncer is not null)
        {
            try
            {
                if (await _store.GetTaskAsync(taskId, ct).ConfigureAwait(false) is { } card)
                {
                    var key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"kanban:assign-line:{taskId:D}:{result.Version}");
                    await _assignAnnouncer.AnnounceAsync(
                        new AssignAnnouncement(taskId, card.OriginGcId, card.Title, agent, actor, key, options.Reason), ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _onWaitSinkFailure?.Invoke(ex);
            }
        }

        return result;
    }

    /// <summary>
    /// Withdraws a task: the only way into <see cref="TaskState.Withdrawn"/> (doc 12, "Withdrawn state"). The gates are
    /// <see cref="TaskTransitionRules.EvaluateWithdrawal"/>. The row keeps its history; one <c>task.transitioned</c> event and a GC
    /// reason line are added. Dependents stop being blocked by it (exclusive graph lock, like Done) but are not moved.
    /// </summary>
    public async Task<TaskWithdrawalStatus> WithdrawAsync(Guid taskId, TaskActor actor, string reason, CancellationToken ct = default)
    {
        // A reason with a NUL cannot be stored, so it counts as no usable reason.
        if (reason.Contains('\0', StringComparison.Ordinal))
        {
            return TaskWithdrawalStatus.MissingReason;
        }

        var status = await FinishAsync(await _store.WithdrawAsync(taskId, actor, reason, ct).ConfigureAwait(false), actor, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        return status;
    }

    /// <summary>
    /// Adds "<paramref name="blockerId"/> blocks <paramref name="blockedId"/>". Runs under the exclusive graph lock, so two
    /// concurrent inserts that would close a cycle cannot both pass.
    /// </summary>
    public async Task<EdgeResult> AddBlockerAsync(Guid blockedId, Guid blockerId, TaskActor actor, CancellationToken ct = default)
    {
        var options = await OptionsForTaskAsync(blockedId, ct).ConfigureAwait(false);
        var result = await FinishAsync(
            await _store.AddBlockerAsync(blockedId, blockerId, actor, options.MaxBlockersPerTask, options.MaxTasksPerProject, ct).ConfigureAwait(false), actor, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(blockedId, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Removes an edge. Takes the same exclusive graph lock as adding one.</summary>
    public async Task<EdgeResult> RemoveBlockerAsync(Guid blockedId, Guid blockerId, TaskActor actor, CancellationToken ct = default)
    {
        var result = await FinishAsync(await _store.RemoveBlockerAsync(blockedId, blockerId, actor, ct).ConfigureAwait(false), actor, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(blockedId, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Records a gate decision (doc 12, WP9). Owner gates are decided by the owner; council gates by the council hook, which
    /// passes the system actor and the council decision id. Recording changes no state; the next Review to Done reads it.
    /// </summary>
    public async Task<TransitionResult> RecordGateDecisionAsync(
        Guid taskId, TaskGateOutcome outcome, TaskActor actor, string reference, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        var seen = await _store.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        if (seen is null)
        {
            return TransitionResult.Invalid(TransitionOutcome.UnknownTask);
        }

        if (seen.Gate == TaskGate.None)
        {
            return TransitionResult.Invalid(TransitionOutcome.NotATransition);
        }

        var authorised = seen.Gate == TaskGate.Owner
            ? actor.Kind == TaskActorKind.Owner
            : actor.Kind == TaskActorKind.System;
        if (!authorised)
        {
            return TransitionResult.Refused(TransitionOutcome.NotAuthorised, []);
        }

        var recorded = await _store.RecordGateDecisionAsync(taskId, outcome, actor, reference, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        return recorded;
    }

    /// <summary>
    /// Sets the reviewer-approval flag on a card in Review (doc 12, PR cards). The flag moves nothing: Done still needs the
    /// merge (for PR cards) or the normal rules. The reviewer is the owner or an agent that is not the assignee.
    /// </summary>
    public async Task<TransitionResult> RecordReviewApprovalAsync(Guid taskId, TaskActor reviewer, CancellationToken ct = default)
    {
        var result = await _store.RecordReviewApprovalAsync(taskId, reviewer, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Consumes a merged-PR event (doc 21's <c>pr_event</c>, WP12). Every card linked to <paramref name="prRef"/> that is in
    /// Review moves to Done through the normal transition path with the merge flag set. A PR closed without merging is not
    /// handled here: its card stays where it is (doc 12, <c>kanban.pr_closed_unmerged</c> = hold_flagged).
    /// </summary>
    public async Task<IReadOnlyList<PrMergeOutcome>> PrMergedAsync(string prRef, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prRef);
        var outcomes = new List<PrMergeOutcome>();
        foreach (var taskId in await _store.FindTaskIdsByLinkAsync(TaskLinkKind.Pr, prRef, ct).ConfigureAwait(false))
        {
            var current = await _store.GetTaskAsync(taskId, ct).ConfigureAwait(false);
            if (current is null)
            {
                continue;
            }

            var result = await TransitionCoreAsync(taskId, TaskState.Done, TaskActor.SystemActor, $"pull request merged: {prRef}",
                current.Version, prMerged: true, ct).ConfigureAwait(false);
            outcomes.Add(new PrMergeOutcome(taskId, result));
        }

        return outcomes;
    }

    /// <summary>
    /// Creates a Backlog card from a message (doc 12, WP6, "pin"). The card's origin GC is the message's GC, and the message
    /// is kept twice: as <c>origin_message_id</c> (the database checks it against the GC) and as a <c>gc</c> task link.
    /// <paramref name="gcId"/> is the GC the pin is made from; a message in any other GC, or an unknown message, is refused
    /// and creates nothing. <paramref name="importJobId"/> marks the card as created by a portability import job (doc 44
    /// section 8.8), stored in <c>tasks.import_job_id</c>; ordinary pins leave it null.
    /// </summary>
    public Task<CreateFromMessageResult> CreateFromMessageAsync(
        Guid projectId, Guid gcId, Guid messageId, string title, TaskActor actor, CancellationToken ct = default) =>
        CreateFromMessageAsync(projectId, gcId, messageId, title, actor, null, ct);

    /// <inheritdoc cref="CreateFromMessageAsync(Guid, Guid, Guid, string, TaskActor, CancellationToken)"/>
    /// <param name="importJobId">The import job that creates the card, or null for an ordinary pin.</param>
    public async Task<CreateFromMessageResult> CreateFromMessageAsync(
        Guid projectId, Guid gcId, Guid messageId, string title, TaskActor actor, string? importJobId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (importJobId is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(importJobId);
        }

        // kanban.pin_permission = owner: only the owner pins by hand; an import is the system's (doc 12, WP6).
        var pins = await OptionsForProjectAsync(projectId, ct).ConfigureAwait(false);
        if (pins.PinPermission == KanbanPinAccess.Owner && actor.Kind is not (TaskActorKind.Owner or TaskActorKind.System))
        {
            return CreateFromMessageResult.Refused(CreateFromMessageStatus.NotAuthorised);
        }

        var created = await FinishAsync(
            await _store.CreateFromMessageAsync(projectId, gcId, messageId, title, actor, importJobId, ct).ConfigureAwait(false), actor, ct).ConfigureAwait(false);
        await NotifyBoardChangedAsync(projectId, ct).ConfigureAwait(false);
        return created;
    }

    private const int _maxOwnedCardsRead = 500;

    /// <inheritdoc cref="IAgentCardReader.ListOpenAsync"/>
    public async Task<IReadOnlyList<AgentCard>> ListOpenAsync(Guid agentId, int limit, CancellationToken ct = default)
    {
        if (agentId == Guid.Empty || limit < 1)
        {
            return [];
        }

        // Read a bounded set (an agent owning more than this is a board problem), then order by the shared display order before the cut, so the cut keeps the right cards. Ordering is the shared display order, applied before the cut so the cut keeps the right cards.
        var rows = await _store.ListOpenByOwnerAsync(agentId, _maxOwnedCardsRead, ct).ConfigureAwait(false);
        return [.. AgentCardsText.Order(rows.Select(r => new AgentCard(r.Id, r.Title, r.State, r.ProjectId, r.OriginGcId, r.Version, r.UpdatedAt))).Take(limit)];
    }

    /// <inheritdoc cref="ITaskIntake.CreateAsync"/>
    public async Task<IntakeCreateResult> CreateAsync(IntakeCreateRequest request, TaskActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Title);
        var created = await FinishAsync(await _store.CreateIntakeAsync(request, actor, ct).ConfigureAwait(false), actor, ct).ConfigureAwait(false);
        if (created.Status == IntakeCreateStatus.Created)
        {
            await NotifyBoardChangedAsync(request.ProjectId, ct).ConfigureAwait(false);
        }

        return created;
    }

    /// <summary>
    /// Adds a link to a task (doc 12, Links). The reference is checked for shape first, then a GC link is checked for an
    /// existing GC, then the task row is locked and the link inserted. A refused reference writes nothing.
    /// <para>
    /// No <c>task.link_added</c> event is written: the <c>task_events</c> CHECK constraint (migration 0001_kanban_gates) does
    /// not allow that kind, and adding it needs a migration. Until then the <paramref name="actor"/> is not recorded.
    /// </para>
    /// </summary>
    public async Task<AddLinkResult> AddLinkAsync(Guid taskId, TaskLinkKind kind, string reference, TaskActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        _ = actor;
        var problem = TaskLinkReferences.Check(kind, reference);
        if (problem is not null)
        {
            return AddLinkResult.Refuse(new LinkRefusal(kind, LinkRefusalReason.Malformed, problem));
        }

        if (kind == TaskLinkKind.Gc && !await _gcExistence.ExistsAsync(Guid.ParseExact(reference, "D"), ct).ConfigureAwait(false))
        {
            return AddLinkResult.Refuse(new LinkRefusal(kind, LinkRefusalReason.UnknownGc, "No GC has this id."));
        }

        var added = await _store.AddLinkAsync(taskId, kind, reference, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        return added;
    }

    /// <summary>
    /// Adds acceptance criteria to a task that has not started (doc 12, "Acceptance contract and verifier-only pass flags", PROPOSED).
    /// The owner, the system or a planner agent writes the list; the assignee cannot, and a criterion cannot be edited or removed afterwards.
    /// </summary>
    public async Task<AddCriteriaResult> AddAcceptanceCriteriaAsync(
        Guid taskId, IReadOnlyList<AcceptanceCriterionSpec> criteria, TaskActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        if (criteria.Count == 0 || criteria.Any(c => c is null || !c.IsValid()))
        {
            return AddCriteriaResult.Of(AddCriteriaStatus.Invalid);
        }

        var added = await _store.AddCriteriaAsync(taskId, criteria, actor, ct).ConfigureAwait(false);
        await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        return added;
    }

    /// <summary>A task's acceptance criteria with their pass flags, in order. Read-only, no locks.</summary>
    public Task<IReadOnlyList<AcceptanceCriterion>> GetAcceptanceCriteriaAsync(Guid taskId, CancellationToken ct = default) =>
        _store.ListCriteriaAsync(taskId, ct);

    /// <summary>Every criterion of a board's tasks with its pass flag, grouped by task. Read-only, no locks.</summary>
    public Task<IReadOnlyList<AcceptanceCriterion>> GetAcceptanceCriteriaForProjectAsync(Guid projectId, CancellationToken ct = default) =>
        _store.ListCriteriaForProjectAsync(projectId, ct);

    /// <summary>
    /// Sets one criterion's pass flag. The system actor must name a <c>check_runs</c> row that passed (the verifier's path, normally
    /// <see cref="RecordCheckRunAsync"/>); a named reviewer, which is the owner or the agent that recorded the review approval, names no
    /// run. The assignee and any other agent are refused: an agent's self-report never sets a pass.
    /// </summary>
    public async Task<CriterionPassResult> RecordCriterionPassAsync(
        Guid taskId, Guid criterionId, TaskActor actor, Guid? checkRunId = null, CancellationToken ct = default)
    {
        var result = await _store.RecordCriterionPassAsync(taskId, criterionId, actor, checkRunId, ct).ConfigureAwait(false);
        if (result.Status == CriterionPassStatus.Passed)
        {
            await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<AcceptanceVerdictResult> RecordCheckRunAsync(VerifiedCheckRun run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Verdict != "pass" || TaskLinkReferences.Check(TaskLinkKind.Pr, run.PullRequestRef) is not null)
        {
            return new AcceptanceVerdictResult(0, 0);
        }

        var touched = 0;
        var passed = 0;
        foreach (var taskId in await _store.FindTaskIdsByLinkAsync(TaskLinkKind.Pr, run.PullRequestRef, ct).ConfigureAwait(false))
        {
            var count = await _store.RecordGatePassesAsync(taskId, run.CheckRunId, ct).ConfigureAwait(false);
            if (count > 0)
            {
                touched++;
                passed += count;
                await NotifyTaskChangedAsync(taskId, ct).ConfigureAwait(false);
            }
        }

        return new AcceptanceVerdictResult(touched, passed);
    }

    /// <summary>
    /// Read-only start check for the dispatch path (doc 12, Interception). The coding harness calls it before it creates a
    /// worktree. It takes no lock and writes nothing; <see cref="TransitionAsync"/> repeats the check under lock.
    /// </summary>
    public async Task<StartCheck> CheckStartAsync(Guid taskId, CancellationToken ct = default)
    {
        var incoming = await _store.ListBlockersAsync(taskId, ct).ConfigureAwait(false);
        var states = new Dictionary<Guid, TaskState>();
        foreach (var blockerId in incoming.Select(e => e.BlockerId).Distinct())
        {
            if (await _store.GetTaskAsync(blockerId, ct).ConfigureAwait(false) is { } row)
            {
                states[blockerId] = row.State;
            }
        }

        return BlockedStatus.CheckStart(taskId, incoming, states);
    }

    /// <summary>A task row by id, or null. Read-only, no locks; the wire move handler uses it to check a card's project before moving it.</summary>
    public Task<TaskRecord?> GetTaskAsync(Guid taskId, CancellationToken ct = default) => _store.GetTaskAsync(taskId, ct);

    /// <summary>One bounded read of a column across boards (see <see cref="TaskStateQuery"/>). Read-only, no locks.</summary>
    public Task<IReadOnlyList<TaskRecord>> ListByStateAsync(TaskStateQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _store.ListByStateAsync(query, ct);
    }

    /// <summary>The distinct agents that own a task in the column, across boards (empty means all). Read-only, no locks.</summary>
    public Task<IReadOnlyList<Guid>> ListOwnersInStateAsync(IReadOnlyCollection<Guid> projectIds, TaskState state, CancellationToken ct = default) =>
        _store.ListOwnersInStateAsync(projectIds, state, ct);

    /// <summary>The links of a task (PRs, commits, GCs, Vault documents), in kind then reference order. Read-only.</summary>
    public Task<IReadOnlyList<TaskLink>> ListLinksAsync(Guid taskId, CancellationToken ct = default) => _store.ListLinksAsync(taskId, ct);

    /// <summary>The titles of the given tasks, keyed by id. Ids with no task are left out. Read-only.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> GetTitlesAsync(IEnumerable<Guid> taskIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        var titles = new Dictionary<Guid, string>();
        foreach (var id in taskIds.Distinct())
        {
            if (await _store.GetTaskAsync(id, ct).ConfigureAwait(false) is { } row)
            {
                titles[id] = row.Title;
            }
        }

        return titles;
    }

    /// <summary>
    /// The project board: every task with its unfinished blockers and their titles (doc 12, board view). Withdrawn tasks are
    /// left out unless the overload with <c>includeWithdrawn</c> asks for them; they still count in the blocker states. Read-only,
    /// no locks: a snapshot is a consistent read of one statement per table, which is enough for a view that the
    /// client re-reads on each board event.
    /// </summary>
    public Task<KanbanBoardSnapshot> GetBoardSnapshotAsync(Guid projectId, CancellationToken ct = default) =>
        GetBoardSnapshotAsync(projectId, includeWithdrawn: false, ct);

    /// <inheritdoc cref="GetBoardSnapshotAsync(Guid, CancellationToken)"/>
    public async Task<KanbanBoardSnapshot> GetBoardSnapshotAsync(Guid projectId, bool includeWithdrawn, CancellationToken ct = default)
    {
        var tasks = await _store.ListByProjectAsync(projectId, ct).ConfigureAwait(false);
        var edges = await _store.ListEdgesForProjectAsync(projectId, ct).ConfigureAwait(false);
        var byId = tasks.ToDictionary(t => t.Id, t => t);
        var states = byId.ToDictionary(kv => kv.Key, kv => kv.Value.State);

        var cards = tasks.Where(task => includeWithdrawn || task.State != TaskState.Withdrawn).Select(task =>
        {
            var unfinished = BlockedStatus.UnfinishedBlockers(task.Id, edges, states);
            var titles = unfinished
                .Select(id => byId.TryGetValue(id, out var blocker) ? blocker.Title : "(unknown task)")
                .ToList();
            return new KanbanBoardCard(task.Id, task.Title, KanbanText.ToSql(task.State), task.OwnerAgentId, unfinished, titles, task.Version);
        }).ToList();

        return new KanbanBoardSnapshot(projectId, cards);
    }

    /// <summary>The settings of the task's project for a call on one task. An unknown task gets the constructor options; the store refuses it.</summary>
    private async Task<TaskServiceOptions> OptionsForTaskAsync(Guid taskId, CancellationToken ct)
    {
        if (_policy is null)
        {
            return _options;
        }

        var task = await _store.GetTaskAsync(taskId, ct).ConfigureAwait(false);
        return task is null ? _options : await _policy.GetAsync(task.ProjectId, ct).ConfigureAwait(false);
    }

    private async Task<TaskServiceOptions> OptionsForProjectAsync(Guid projectId, CancellationToken ct) =>
        _policy is null ? _options : await _policy.GetAsync(projectId, ct).ConfigureAwait(false);

    /// <summary>Tells the change observers that the board of the task's project changed. Best effort, after the commit.</summary>
    private async Task NotifyTaskChangedAsync(Guid taskId, CancellationToken ct)
    {
        if (_changeObservers.Count == 0)
        {
            return;
        }

        try
        {
            var card = await _store.GetTaskAsync(taskId, ct).ConfigureAwait(false);
            if (card is not null)
            {
                await NotifyBoardChangedAsync(card.ProjectId, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            _onWaitSinkFailure?.Invoke(ex);
        }
    }

    private async Task NotifyBoardChangedAsync(Guid projectId, CancellationToken ct)
    {
        foreach (var observer in _changeObservers)
        {
            try
            {
                await observer.OnBoardChangedAsync(projectId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                _onWaitSinkFailure?.Invoke(ex);
            }
        }
    }

    /// <summary>
    /// Reports each blocked or unblocked card that an agent holds to the wait sink (doc 12, doc 23). Runs after the commit, so presence
    /// never shows a wait the board does not have. Best effort: a lookup or sink failure goes to the failure hook, never to the caller.
    /// </summary>
    private async Task ReportWaitsAsync(IReadOnlyList<KanbanBlockedChange> changes, CancellationToken ct)
    {
        if (_waitSink is null || changes.Count == 0)
        {
            return;
        }

        foreach (var change in changes)
        {
            try
            {
                var card = await _store.GetTaskAsync(change.TaskId, ct).ConfigureAwait(false);
                if (card?.OwnerAgentId is { } agentId)
                {
                    await _waitSink.OnWaitChangedAsync(agentId, _time.GetUtcNow(), change.Blocked, ct).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                _onWaitSinkFailure?.Invoke(ex);
            }
        }
    }

    /// <summary>
    /// Posts one reason line per committed task event into the task's GC (doc 12, WP6). The line is a <c>system</c> event
    /// whose client message id is <c>kanban:&lt;taskId&gt;:&lt;eventSeq&gt;</c>: the event seq is unique and stable, so a repeat
    /// of the same line is answered with the original and never duplicated.
    /// <para>
    /// The GC log has its own transaction, so the line cannot join the task's transaction. It is posted after commit: the
    /// board change is never rolled back by a GC failure, and a failed post surfaces as an exception to the caller, who
    /// can retry the same change knowing the board already has it. An archived GC takes no new events (doc 01), so its
    /// lines are skipped and the change stands.
    /// </para>
    /// </summary>
    private async Task PostReasonLinesAsync(IReadOnlyList<KanbanReasonLine> lines, TaskActor actor, CancellationToken ct)
    {
        foreach (var line in lines)
        {
            if (_gcLog is not null)
            {
                await AppendReasonLineAsync(line, actor, ct).ConfigureAwait(false);
            }

            await NotifyTransitionAsync(line, ct).ConfigureAwait(false);
        }
    }

    private async Task AppendReasonLineAsync(KanbanReasonLine line, TaskActor actor, CancellationToken ct)
    {
        var request = new AppendRequest(line.GcId, GcEventKinds.System, AuthorKind.System, TaskActor.SystemActor.Id,
            SourceTrust.System, $"kanban:{line.TaskId:D}:{line.EventSeq}")
        {
            PayloadJson = KanbanPayload.Build(
                ("kind", "kanban.reason"),
                ("task_id", line.TaskId.ToString("D")),
                ("task_event_seq", line.EventSeq.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("title", line.Title),
                ("from", line.From),
                ("to", line.To),
                ("reason", line.Reason),
                ("actor", actor.ToText())),
        };
        try
        {
            await _gcLog!.AppendAsync(request, ct).ConfigureAwait(false);
        }
        catch (GcArchivedException)
        {
            // Archived GCs take no new events; the board change stands without its line.
        }
    }

    private async Task NotifyTransitionAsync(KanbanReasonLine line, CancellationToken ct)
    {
        if (_transitionObservers.Count == 0)
        {
            return;
        }

        var notice = new KanbanTransitionNotice(line.TaskId, line.GcId, line.Title, line.From, line.To, line.Reason, line.EventSeq);
        foreach (var observer in _transitionObservers)
        {
            try
            {
                await observer.OnTransitionAsync(notice, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                _onWaitSinkFailure?.Invoke(ex);
            }
        }
    }

    /// <summary>The default <see cref="IGcExistence"/>: asks the store, which reads the <c>gc</c> table.</summary>
    private sealed class StoreGcExistence(IKanbanTaskStore store) : IGcExistence
    {
        public Task<bool> ExistsAsync(Guid gcId, CancellationToken ct = default) => store.GcExistsAsync(gcId, ct);
    }
}

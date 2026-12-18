using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Turns.Freehand;

namespace Bazaar.Server.Agents.Turns.Start;

/// <summary>
/// Turns due inbox items into one <see cref="ITurnRunner.RunAsync"/> call (doc 06, "Wake model" and "Turn loop" step 1; doc 38,
/// Chain depth). It peeks the due items, reads their chain depths and starts one turn for the batch. It claims nothing itself:
/// the runner claims the peeked items by id.
/// </summary>
/// <remarks>
/// The wake reason is the kind of the highest-priority item. The chain depth is the largest depth any item reports; a
/// <c>ryusei_*</c> item whose depth cannot be read counts as <see cref="TurnStarterOptions.UnknownRyuseiDepth"/>, never as 0.
/// </remarks>
public sealed class TurnStarter(
    IDueInboxReader inbox,
    IWakeChainDepthSource depths,
    ITurnRunner runner,
    TurnStarterOptions options,
    IEnumerable<ITaskSessionHook>? taskHooks = null,
    IActiveTaskSource? activeTasks = null,
    IHarnessProfileSource? profiles = null)
{
    private const string _ryuseiPrefix = "ryusei_";
    private readonly ITaskSessionHook[] _taskHooks = taskHooks?.ToArray() ?? [];

    /// <summary>Starts one turn for the due items of the request's agent, or returns <see cref="TurnStartResult.NothingDue"/>.</summary>
    /// <exception cref="ArgumentException">The holder or route is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">MaxItems is below 1.</exception>
    public async Task<TurnStartResult> StartAsync(TurnStartRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Holder);
        // A blank route is valid: the gateway then resolves the agent's own policy default route (doc 05, per-agent routing).
        ArgumentNullException.ThrowIfNull(request.Route);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.MaxItems, 1);

        var due = await inbox.PeekDueAsync(request.AgentId, request.MaxItems, ct).ConfigureAwait(false);
        if (due.Count == 0)
            return TurnStartResult.NothingDue;

        // The peek is in claim order, so the first item is the highest priority.
        var wakeReason = due[0].Kind;
        var depth = await ReadChainDepthAsync(due, ct).ConfigureAwait(false);

        // The first item that is backed by a GC line is the trigger line of the turn (doc 06, GC backread).
        var trigger = due.FirstOrDefault(item => item.GcId.HasValue && item.GcSeq.HasValue);
        var ids = due.Select(item => item.InboxItemId).ToList();

        // A card wake runs in the card's session, so hard taint carries across the turns of one task (doc 06, "Session key").
        // Any other wake keeps the session the scheduler gave it: one per wake.
        var task = due.FirstOrDefault(IsTaskItem);
        var sessionId = task is not null && TryParseTaskId(task.SourceRef, out var cardId)
            ? TaskSessionKey.For(request.AgentId, cardId)
            : request.SessionId;

        var turn = new TurnRunRequest(
            request.AgentId,
            sessionId,
            request.Role,
            wakeReason,
            ids,
            request.Holder,
            request.Route,
            request.ToolAllowlist,
            TriggerGcId: trigger?.GcId?.ToString("D"),
            TriggerGcSeq: trigger?.GcSeq,
            ChainDepth: depth,
            InboxRefs: due.Select(item => new InboxItemRef(item.Kind, item.SourceRef, item.GcId, item.GcSeq)).ToList())
        {
            // The owner's per-agent choice (doc 06 "Harness profiles", item 2). With no source every agent runs guided.
            Profile = profiles is null ? HarnessProfile.Guided : await profiles.GetAsync(request.AgentId, ct).ConfigureAwait(false),
        };

        // An onboarding wake offers no tool: the agent only introduces itself (doc 06, "Onboarding of hired agents", read-only floor).
        if (due.Any(item => item.Kind == InboxKind.Onboarding))
            turn = turn with { ToolAllowlist = [] };
        // A freehand actor turn that has tools also gets the working-context tools (doc 17 "Freehand profile", item 2).
        else if (turn.Profile == HarnessProfile.Freehand && turn.Role == TurnRole.Actor && turn.ToolAllowlist.Count > 0)
            turn = turn with { ToolAllowlist = FreehandToolOffer.WithContextTools(turn.ToolAllowlist) };

        // A task wake (a card assignment whose source is the card id) starts the task session hooks before the first turn.
        if (task is not null)
            await StartTaskSessionAsync(request with { SessionId = sessionId }, trigger, task, ct).ConfigureAwait(false);
        else if (activeTasks is not null && _taskHooks.Length > 0 && request.Role == TurnRole.Actor)
        {
            // The held card's own session, so the worktree and the taint of the card carry over to this wake too.
            if (await StartActiveTaskSessionAsync(request, ct).ConfigureAwait(false) is { } cardSession)
                turn = turn with { SessionId = cardSession };
        }

        var outcome = await runner.RunAsync(turn, ct).ConfigureAwait(false);
        return new TurnStartResult(true, outcome, ids, wakeReason, depth);
    }

    /// <summary>A card assignment whose source ref names a card. The kind is <see cref="InboxKind.Assignment"/> (doc 12).</summary>
    private static bool IsTaskItem(InboxRow item) =>
        item.Kind == InboxKind.Assignment && TryParseTaskId(item.SourceRef, out _);

    /// <summary>
    /// The card id in an assignment item's source ref: the bare id, or the key the assignment wake writes, <c>kanban:assign:&lt;task id&gt;:&lt;version&gt;</c>
    /// (doc 12, "Assignment wake"). Anything else is not a card assignment.
    /// </summary>
    internal static bool TryParseTaskId(string? sourceRef, out Guid taskId)
    {
        taskId = Guid.Empty;
        if (string.IsNullOrEmpty(sourceRef))
        {
            return false;
        }

        if (Guid.TryParse(sourceRef, out taskId))
        {
            return true;
        }

        // A resume wake (doc 12, "Resume of stalled In progress cards") names its card the same way.
        var prefix = sourceRef.StartsWith("kanban:resume:", StringComparison.Ordinal) ? "kanban:resume:" : "kanban:assign:";
        if (!sourceRef.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = sourceRef.AsSpan(prefix.Length);
        var colon = rest.IndexOf(':');
        return colon > 0 && Guid.TryParse(rest[..colon], out taskId);
    }

    /// <summary>
    /// A wake that is not about a card, for an agent that holds one In progress: starts the card's task session the same way, so the worktree is there for
    /// the coding tools. Best effort and never fatal: a hook that fails leaves the tools to report <c>no_worktree</c>, as before.
    /// </summary>
    private async Task<Guid?> StartActiveTaskSessionAsync(TurnStartRequest request, CancellationToken ct)
    {
        ActiveTask? active;
        try
        {
            active = await activeTasks!.ActiveTaskAsync(request.AgentId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }

        if (active is null)
            return null;

        var cardSession = TaskSessionKey.For(request.AgentId, active.TaskId);
        var start = new TaskSessionStart(cardSession, request.AgentId, RepoRef: null, TaskSlug: null, GcId: active.GcId, TaskId: active.TaskId);
        foreach (var hook in _taskHooks)
        {
            try
            {
                await hook.StartAsync(start, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Held already, or the agent has no repository: either way the turn goes on and a coding tool says why it cannot run.
            }
        }

        return cardSession;
    }

    /// <summary>Calls every task hook's StartAsync. A hook that reports an already held worktree (InvalidOperationException) is skipped.</summary>
    private async Task StartTaskSessionAsync(TurnStartRequest request, InboxRow? trigger, InboxRow task, CancellationToken ct)
    {
        var start = new TaskSessionStart(
            request.SessionId,
            request.AgentId,
            RepoRef: null,
            TaskSlug: null,
            GcId: trigger?.GcId,
            TaskId: TryParseTaskId(task.SourceRef, out var taskId) ? taskId : null);

        foreach (var hook in _taskHooks)
        {
            try
            {
                await hook.StartAsync(start, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The session already holds a worktree; the coding side documents this as the signal to continue.
            }
        }
    }

    /// <summary>The largest depth any item reports, with unreadable ryusei depths counted as the fail-closed value.</summary>
    private async Task<int> ReadChainDepthAsync(IReadOnlyList<InboxRow> due, CancellationToken ct)
    {
        var depth = 0;
        foreach (var item in due)
        {
            var itemDepth = await depths.ChainDepthAsync(item.Kind, item.SourceRef, ct).ConfigureAwait(false);
            if (itemDepth is null && item.Kind.StartsWith(_ryuseiPrefix, StringComparison.Ordinal))
                itemDepth = options.UnknownRyuseiDepth;
            if (itemDepth is { } value)
                depth = Math.Max(depth, value);
        }

        return depth;
    }
}

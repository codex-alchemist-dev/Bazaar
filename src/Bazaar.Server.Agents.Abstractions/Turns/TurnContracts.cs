using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Inbox;

namespace Bazaar.Server.Agents.Turns;

// Seams between the turn-loop work packages (doc 06 WP4, WP5, WP6, WP8). Each implementation lives in its own folder
// and is composed by the host. Tests code against the fakes, not against each other.
// TODO(component): move this folder into the agent-runtime Bazaar Component once PR #125 merges.

/// <summary>Inputs for building the model context of one turn (doc 06 "Context assembly").</summary>
public sealed record TurnContextRequest(
    Guid AgentId,
    Guid TurnId,
    TurnRole Role,
    string WakeReason,
    IReadOnlyList<Guid> InboxItemIds,
    string? TriggerGcId = null,
    long? TriggerGcSeq = null,
    IReadOnlyList<InboxItemRef>? InboxRefs = null);

/// <summary>
/// The assembled context. <see cref="Messages"/> is the text the model sees. <see cref="ManifestJson"/> records ids,
/// version ids and hashes only, never text, so a turn can be reproduced (doc 06).
/// </summary>
public sealed record ContextPlan(IReadOnlyList<ModelMessage> Messages, string ManifestJson);

/// <summary>Builds the context for one turn under the section budgets (doc 06 "Context assembly").</summary>
public interface ITurnContextAssembler
{
    Task<ContextPlan> BuildAsync(TurnContextRequest request, CancellationToken cancellationToken);
}

/// <summary>Outcome of one tool call after policy, approval and logging (doc 06 "Tool dispatch", doc 15).</summary>
public enum ToolDispatchOutcome
{
    /// <summary>The tool ran; <see cref="ToolDispatchResult.ResultJson"/> holds its result.</summary>
    Executed,

    /// <summary>Policy refused the call. Nothing ran.</summary>
    Denied,

    /// <summary>The call needs an owner approval first. Nothing ran.</summary>
    PendingApproval,

    /// <summary>The call was in flight at a crash and is not idempotent. Recorded as unknown; the model is told (doc 06).</summary>
    Unknown,
}

/// <summary>A tool call the runtime asks the dispatcher to run for an agent turn.</summary>
public sealed record ToolDispatchRequest(
    Guid AgentId,
    Guid TurnId,
    Guid SessionId,
    TurnRole Role,
    ModelToolCall Call,
    bool Idempotent,
    int ChainDepth = 0,
    string? GcId = null);

/// <summary>The result of one dispatch. <see cref="ResultJson"/> is set only for <see cref="ToolDispatchOutcome.Executed"/>.</summary>
/// <param name="Denial">Set for <see cref="ToolDispatchOutcome.Denied"/> and <see cref="ToolDispatchOutcome.PendingApproval"/>: the typed form the model reads.</param>
/// <param name="ApprovalArgsHash">For <see cref="ToolDispatchOutcome.PendingApproval"/>: the hex dispatch hash (doc 15) of the call as it would run, so after a hook narrowed the arguments it is the hash of the narrowed arguments.</param>
/// <param name="ApprovalNote">For a pending approval a hook asked for: the plain-words reason the approval card shows next to the arguments.</param>
public sealed record ToolDispatchResult(ToolDispatchOutcome Outcome, string? ResultJson = null, string? Reason = null, ToolDenial? Denial = null, string? ApprovalArgsHash = null, string? ApprovalNote = null)
{
    /// <summary>Compatible constructor from before the approval hash and note were added (doc 49 section 8: nothing is removed without a deprecation release).</summary>
    /// <param name="outcome">What the dispatch did.</param>
    /// <param name="resultJson">The result JSON, set only for an executed call.</param>
    /// <param name="reason">The plain-words reason for a denial.</param>
    /// <param name="denial">The typed denial the model reads.</param>
    public ToolDispatchResult(ToolDispatchOutcome outcome, string? resultJson, string? reason, ToolDenial? denial)
        : this(outcome, resultJson, reason, denial, null, null)
    {
    }

    /// <summary>Compatible deconstruction of the original four-component shape.</summary>
    /// <param name="outcome">What the dispatch did.</param>
    /// <param name="resultJson">The result JSON.</param>
    /// <param name="reason">The reason.</param>
    /// <param name="denial">The typed denial.</param>
    public void Deconstruct(out ToolDispatchOutcome outcome, out string? resultJson, out string? reason, out ToolDenial? denial)
    {
        outcome = Outcome;
        resultJson = ResultJson;
        reason = Reason;
        denial = Denial;
    }
}

/// <summary>Runs one tool call with grants, the taint gate and logging (doc 06 WP6, doc 15).</summary>
public interface IToolDispatcher
{
    Task<ToolDispatchResult> InvokeAsync(ToolDispatchRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Where an agent's post goes (doc 06 "Turn loop" step 5). The implementation runs the loop guard, then parses and validates
/// mentions, then appends through the GC log writer. A guard trip throws <see cref="Posting.AgentPostRefusedException"/> and appends
/// nothing. See <see cref="Posting.GcAgentPostSink"/> for the exact list of what a post goes through.
/// </summary>
public interface IAgentPostSink
{
    Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, CancellationToken cancellationToken);

    /// <summary>
    /// Posts with the wake that started the turn, so the sink can work out how deep a nested @mention chain is (PROPOSED, doc 06 "Loop guards").
    /// A sink that does not track depth ignores <paramref name="origin"/>.
    /// </summary>
    Task PostAsync(Guid agentId, Guid turnId, string gcId, string text, AgentPostOrigin origin, CancellationToken cancellationToken) =>
        PostAsync(agentId, turnId, gcId, text, cancellationToken);
}

/// <summary>The GC line that woke a turn, when there was one.</summary>
/// <param name="TriggerGcId">The trigger GC, or null for a wake with no GC line.</param>
/// <param name="TriggerGcSeq">The trigger line's sequence in that GC, or null.</param>
public sealed record AgentPostOrigin(Guid? TriggerGcId, long? TriggerGcSeq);

/// <summary>
/// Names the GC a turn's final message goes to when the wake itself has no trigger GC (doc 06 "Turn loop" step 5). A wake that is
/// not backed by a GC line, such as a card assignment, asks the components that own it. The first target that answers wins; a turn
/// with a trigger GC never asks.
/// </summary>
public interface ITurnReplyTarget
{
    /// <summary>The GC to post the turn's final message in, or null when this target does not know the wake.</summary>
    Task<Guid?> ResolveGcAsync(TurnRunRequest request, CancellationToken cancellationToken);
}

/// <summary>How a turn ended. Set once per turn.</summary>
public enum TurnEndReason
{
    FinalMessage,
    StepCap,
    TokenCeiling,
    WallClock,
    Interrupted,
    GatewayFailed,
    LeaseLost,

    /// <summary>The final message could not be posted because a loop guard refused it. Nothing was appended; the turn fails and its items are released.</summary>
    PostRefused,

    /// <summary>The turn stopped because the agent's token budget (hourly, daily or weekly window) would be exceeded. Nothing further was sent.</summary>
    TokenBudget,

    /// <summary>
    /// The turn paused at a tool boundary because an interrupt frame took the agent (doc 24 section 3). The turn stays running,
    /// keeps its inbox claims and its steps, and is re-entered with <see cref="ITurnResumer"/> when the frame pops. No lease is held.
    /// </summary>
    Suspended,

    /// <summary>
    /// The model reported a context overflow, the runner compacted the history and retried once, and the model overflowed again
    /// (doc 17, tool-result pipeline). The turn fails with this typed reason instead of looping.
    /// </summary>
    ContextOverflow,
}

/// <summary>Result of running one turn loop, including subagent children (doc 06 WP5, WP8).</summary>
public sealed record TurnRunOutcome(Guid TurnId, TurnEndReason Reason, string? Summary, int StepCount);

/// <summary>
/// Parameters for one run. A subagent child sets <see cref="ParentTurnId"/> and <see cref="Depth"/>.
/// <see cref="StepCapOverride"/> lowers the step ceiling for this run only; null keeps the runner's configured cap.
/// </summary>
public sealed record TurnRunRequest(
    Guid AgentId,
    Guid SessionId,
    TurnRole Role,
    string WakeReason,
    IReadOnlyList<Guid> InboxItemIds,
    string Holder,
    string Route,
    IReadOnlyList<string> ToolAllowlist,
    Guid? ParentTurnId = null,
    int Depth = 0,
    string? TriggerGcId = null,
    long? TriggerGcSeq = null,
    int? StepCapOverride = null,
    int ChainDepth = 0,
    IReadOnlyList<InboxItemRef>? InboxRefs = null);

/// <summary>Runs one turn loop for an agent: claim, assemble, call the model, dispatch, post, commit (doc 06 "Turn loop").</summary>
public interface ITurnRunner
{
    Task<TurnRunOutcome> RunAsync(TurnRunRequest request, CancellationToken cancellationToken);
}

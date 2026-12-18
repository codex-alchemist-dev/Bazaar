using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Gateway;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.ToolHooks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Agents.Turns.Tools;

/// <summary>
/// Runs one tool call for an agent turn (doc 06 "Tool dispatch", doc 15). Order: reader check, registry lookup,
/// argument parse, in-flight check, policy decision, execution, then exactly one audit record for the call.
/// </summary>
/// <remarks>
/// The taint gate is not repeated here. <see cref="IToolPolicyEngine"/> owns the Tier 2 hard-taint gate, so a second
/// copy in the dispatcher could only drift from it.
/// <para>
/// Tool failures: a tool that throws (other than cancellation) is not a policy outcome. The call returns
/// <see cref="ToolDispatchOutcome.Executed"/> with the fixed result <c>{"error":"tool failed"}</c>, and the audit
/// record reason is <c>tool_exception:&lt;type name&gt;</c>. The exception message is kept out of both the result
/// and the log, because it can carry host paths or secrets. Cancellation is rethrown after an audit record with
/// outcome Unknown, and the call stays in flight, so a non-idempotent retry reports Unknown.
/// </para>
/// <para>
/// Result taint (doc 15, "Reads for modules"): after a tool returns, <see cref="IToolPolicyEngine.TaintAfterResult"/> gives the
/// session's taint with the result added. When that differs from the taint the call was evaluated with, it is saved through
/// <see cref="ISessionTaintStore"/> before the result is returned, so the next call in the session sees it. A tool that declares
/// <see cref="ToolResultTaint.None"/> leaves the taint as it was, and nothing is saved. A failed save withholds the result (the
/// fixed failure result is returned, reason <c>taint_save_failed:&lt;type name&gt;</c>); a cancelled save writes the audit
/// record with reason <c>cancelled</c> and rethrows. A tool that threw adds no taint: its result is the dispatcher's own text.
/// </para>
/// <para>
/// Hooks (doc 80 section 6.4a): with an <see cref="IToolHookChain"/>, the chain runs after the policy engine and before the tool, and again after
/// the tool returned. It can only tighten: a hook Deny refuses the call, an Ask holds it for approval, and a Modify runs the call with narrower
/// arguments after the policy engine's non-counting probe agrees. A result a hook withholds is replaced by the fixed failure text. Without a
/// chain both stages are skipped.
/// </para>
/// <para>
/// Grants (doc 15, "Approval flow"): with an <see cref="IToolGrantBroker"/>, a call the policy engine (or a hook Ask) holds for approval
/// first looks for a grant bound to its own dispatch hash: approved by the owner's signed decision, not expired, not consumed. A
/// verified grant goes into <see cref="DispatchContext.Grant"/> and the policy engine decides again (a grant never lifts a Deny, and a
/// hard-tainted Tier 2 call runs only because of it). The grant is consumed once the call ran. With no grant the call returns
/// PendingApproval and an owner request is filed through the broker (one live request per hash), its id written to the audit record.
/// Without a broker nothing is looked up or filed and a Tier 2 call stays at PendingApproval.
/// </para>
/// </remarks>
public sealed partial class ToolDispatcher(
    IToolRegistry tools,
    IToolPolicyEngine policy,
    ISessionTaintStore sessionTaint,
    IInFlightCallStore inFlight,
    IAuditLog auditLog,
    TimeProvider time,
    ToolDispatcherOptions? options = null,
    IEnumerable<ITaintRaisedListener>? taintListeners = null,
    ILogger<ToolDispatcher>? logger = null,
    IToolHookChain? hooks = null,
    ILoopGuard? loopGuard = null,
    ILoopTripHandler? loopTrips = null,
    IToolGrantBroker? grants = null) : IToolDispatcher
{
    /// <summary>Grace a self-timed call gets past its own limit, so the tool's own timeout (and its partial output) wins over the dispatcher's backstop.</summary>
    internal static readonly TimeSpan SelfTimedGrace = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest one call may run: the dispatcher's limit, raised to the call's own limit plus <see cref="SelfTimedGrace"/> when the tool sets one
    /// from its arguments (doc 17 "Freehand profile and model-set timeouts", item 1). Never lowered, and "no limit" stays no limit.
    /// </summary>
    internal static TimeSpan CallLimit(TimeSpan configured, ITool implementation, JsonElement args)
    {
        if (configured == Timeout.InfiniteTimeSpan || implementation is not ISelfTimedTool timed || timed.CallTimeout(args) is not { } own || own <= TimeSpan.Zero)
            return configured;
        var wanted = own + SelfTimedGrace;
        return wanted > configured ? wanted : configured;
    }

    private const string _readerTurnReason = "reader turn";
    private const string _unknownToolReason = "unknown tool";
    private const string _malformedArgumentsReason = "malformed arguments";
    private const string _inFlightReason = "in flight at crash";
    private const string _unknownPolicyOutcomeReason = "unknown policy outcome";
    private const string _cancelledReason = "cancelled";
    private const string _toolTimedOutReason = "tool_timeout";
    private const string _toolFailedResult = """{"error":"tool failed"}""";
    private const string _auditKind = "tool.dispatch";

    private readonly IToolRegistry _tools = tools ?? throw new ArgumentNullException(nameof(tools));
    private readonly IToolPolicyEngine _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    private readonly ISessionTaintStore _sessionTaint = sessionTaint ?? throw new ArgumentNullException(nameof(sessionTaint));
    private readonly IInFlightCallStore _inFlight = inFlight ?? throw new ArgumentNullException(nameof(inFlight));
    private readonly IAuditLog _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly ToolDispatcherOptions _options = options ?? ToolDispatcherOptions.Default;
    private readonly SessionLocks _sessionLocks = new();
    private readonly ILogger _log = (ILogger?)logger ?? NullLogger.Instance;

    [LoggerMessage(Level = LogLevel.Warning, Message = "A taint-raised listener failed for session {SessionId}.")]
    private static partial void LogTaintListenerFailed(ILogger logger, Exception exception, Guid sessionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The approval grant {Step} failed for agent {AgentId}; the call is treated as having no grant.")]
    private static partial void LogGrantFailed(ILogger logger, Exception exception, string step, string agentId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording the {Kind} trip of agent {AgentId} failed.")]
    private static partial void LogTripRecordFailed(ILogger logger, Exception exception, string kind, Guid agentId);

    /// <inheritdoc />
    public async Task<ToolDispatchResult> InvokeAsync(ToolDispatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Call);

        var start = _time.GetTimestamp();
        var call = request.Call;
        var argsHash = HashArguments(call.ArgumentsJson);

        if (request.Role == TurnRole.Reader && !_options.ReaderReadOnlyTools.Contains(call.Name))
        {
            return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, _readerTurnReason, cancellationToken, ToolDenialMapper.ForDispatcher(_readerTurnReason));
        }

        if (!_tools.TryGet(call.Name, out var implementation))
        {
            return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, _unknownToolReason, cancellationToken, ToolDenialMapper.ForDispatcher(_unknownToolReason));
        }

        if (!TryParseArguments(call.ArgumentsJson, out var args))
        {
            return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, _malformedArgumentsReason, cancellationToken, ToolDenialMapper.ForDispatcher(_malformedArgumentsReason));
        }

        // A call begun before a crash and never completed may have run. Only an idempotent call is allowed to run again.
        var callKey = $"{request.TurnId:D}:{call.Id}";
        if (!request.Idempotent && await _inFlight.HasUnfinishedAsync(callKey, cancellationToken))
        {
            return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Unknown, _inFlightReason, cancellationToken);
        }

        var taint = await _sessionTaint.LoadAsync(request.SessionId, cancellationToken);
        var context = new DispatchContext(
            AgentId: request.AgentId.ToString("D"),
            SessionId: request.SessionId,
            Role: ToSessionRoles(request.Role),
            Tool: call.Name,
            Platform: null,
            Target: null,
            Args: args,
            Taint: taint,
            Now: _time.GetUtcNow());
        var decision = _policy.Evaluate(context);
        string? hookNote = null;
        VerifiedApproval? grant = null;

        // Hooks run after the policy engine (doc 80 section 6.4a). A policy Deny is final, so the chain is not asked.
        if (hooks is not null && decision.Outcome != PolicyOutcome.Deny)
        {
            var hookOutcome = await EvaluateHooksAsync(hooks, request, context, decision, cancellationToken);
            if (hookOutcome.Verdict == HookVerdict.Deny)
            {
                return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, HookReason(hookOutcome), cancellationToken, ToolDenialMapper.ForHook(hookOutcome.Verdict));
            }

            if (hookOutcome.ModifiedArguments is { } narrowed)
            {
                // The whole policy engine runs again on the narrowed arguments. The probe does not count a quota twice. The new answer
                // must be at least as strict as the first one, and an approval given for the original arguments does not cover these.
                PolicyDecision again;
                try
                {
                    again = _policy.Probe(context with { Args = narrowed });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // An engine that cannot probe cannot vouch for narrowed arguments: fail closed.
                    return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, "hook_modify_unverified", cancellationToken, ToolDenialMapper.ForDispatcher("hook_modify_unverified"));
                }

                if (again.Outcome > decision.Outcome)
                {
                    decision = again;
                }

                args = narrowed.Clone();
                context = context with { Args = args };
                hookNote = $"hook_modified:{hookOutcome.ModifiedBy}:orig={argsHash[..12]}";
                argsHash = HashArguments(args.GetRawText());
            }

            // A hook Ask holds the call for approval. The approval is bound to the final arguments (after any narrowing), so one given for the
            // original arguments never covers these (doc 80 section 6.4a rule 4), and the card shows the hook's reason.
            if (hookOutcome.Verdict == HookVerdict.Ask)
            {
                // An approval bound to these exact final arguments (and taint) answers the Ask; any other call stays held.
                grant = await FindGrantAsync(context, cancellationToken);
                if (grant is null)
                {
                    return await PendAsync(request, context, argsHash, start, HookReason(hookOutcome), ToolDenialMapper.ForHook(hookOutcome.Verdict), HookApprovalNote.For(hookOutcome), cancellationToken);
                }

                context = context with { Grant = grant };
            }
        }

        switch (decision.Outcome)
        {
            case PolicyOutcome.Allow:
                break;

            case PolicyOutcome.RequireApproval:
                {
                    grant ??= await FindGrantAsync(context, cancellationToken);
                    if (grant is not null)
                    {
                        // The engine decides again with the grant in the context: it covers only the same agent, tool and hash, and never a Deny.
                        var withGrant = context with { Grant = grant };
                        if (TryProbe(withGrant) is { Outcome: PolicyOutcome.Allow, Reason: PolicyReason.ApprovedByGrant } approved)
                        {
                            context = withGrant;
                            decision = approved;
                            break;
                        }

                        grant = null;
                    }

                    return await PendAsync(request, context, argsHash, start, decision.Reason.ToString(), ToolDenialMapper.ForPolicy(decision.Outcome, decision.Reason), null, cancellationToken);
                }

            case PolicyOutcome.Deny:
                return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, decision.Reason.ToString(), cancellationToken, ToolDenialMapper.ForPolicy(decision.Outcome, decision.Reason));

            default:
                // Fail closed on an outcome this dispatcher does not know.
                return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, _unknownPolicyOutcomeReason, cancellationToken, ToolDenialMapper.ForDispatcher(_unknownPolicyOutcomeReason));
        }

        // Loop guard (doc 06 "Loop guards"): the same call repeated past runtime.guard.repeat_tool_call is refused before it runs. The call is
        // fingerprinted by tool name and the final arguments, after any hook narrowing.
        if (loopGuard is not null)
        {
            var verdict = loopGuard.Check(new ToolCall(request.AgentId.ToString("D"), ToolCallFingerprint.Of(call.Name, argsHash)) { TurnId = request.TurnId.ToString("D") });
            if (verdict.Tripped)
            {
                var kind = verdict.Kind ?? throw new InvalidOperationException("A tripped verdict has no kind.");
                await RecordLoopTripAsync(request, GcAgentPostSink.GuardKindName(kind), verdict.Reason, cancellationToken);
                var tripReason = "loop_guard:" + GcAgentPostSink.GuardKindName(kind);
                return await StopAsync(request, argsHash, start, ToolDispatchOutcome.Denied, tripReason, cancellationToken, ToolDenialMapper.ForDispatcher(tripReason));
            }
        }

        await _inFlight.BeginAsync(callKey, cancellationToken);
        string resultJson;
        string? failure = null;
        try
        {
            // A contextual tool gets the caller the dispatcher already verified (doc 15). Other tools keep the plain call.
            // One call may not run past ToolCallTimeout. The tool gets a token that the timeout cancels, and the wait itself is bounded
            // too, so a tool that ignores its token still frees the turn slot.
            var limit = CallLimit(_options.ToolCallTimeout, implementation, args);
            using var timeoutSource = limit == Timeout.InfiniteTimeSpan ? null : new CancellationTokenSource(limit, time);
            using var callTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource?.Token ?? CancellationToken.None);
            var callToken = callTimeout.Token;
            var running = implementation is IContextualTool contextual
                ? contextual.ExecuteAsync(args, new ToolCallContext(request.AgentId, request.SessionId, request.TurnId, request.ChainDepth, Guid.TryParse(request.GcId, out var gcId) ? gcId : null), callToken)
                : implementation.ExecuteAsync(args, callToken);
            try
            {
                resultJson = limit == Timeout.InfiniteTimeSpan ? await running : await running.WaitAsync(limit, time, cancellationToken);
            }
            catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested && callToken.IsCancellationRequested))
            {
                // Nobody awaits the abandoned call any more; read its fault so it never surfaces as an unobserved task exception.
                _ = running.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                resultJson = _toolFailedResult;
                failure = _toolTimedOutReason;
            }
        }
        catch (OperationCanceledException)
        {
            // Whether the tool finished is unknown. The marker stays open, and the audit record says so.
            await WriteAuditAsync(request, argsHash, start, ToolDispatchOutcome.Unknown, _cancelledReason, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            resultJson = _toolFailedResult;
            failure = $"tool_exception:{ex.GetType().Name}";
        }

        await _inFlight.CompleteAsync(callKey, cancellationToken);
        if (grant is not null)
        {
            await ConsumeGrantAsync(request, grant, cancellationToken);
        }

        var reason = failure ?? hookNote ?? decision.Reason.ToString();

        // The fixed failure result is the dispatcher's own text, not the tool's, so it adds no taint.
        if (failure is null)
        {
            try
            {
                // Calls of one session can finish together (parallel read tools). The new taint is merged into the session's latest
                // saved taint under a per-session lock, so one call's save never overwrites another's source or fails the
                // never-decreasing rule with a stale snapshot.
                using (await _sessionLocks.AcquireAsync(request.SessionId, cancellationToken))
                {
                    var current = await _sessionTaint.LoadAsync(request.SessionId, cancellationToken);
                    var raised = _policy.TaintAfterResult(current.Equals(taint) ? context : context with { Taint = current }, Guid.CreateVersion7(_time.GetUtcNow()));
                    if (!raised.Equals(current))
                    {
                        await _sessionTaint.SaveAsync(request.SessionId, raised, cancellationToken);

                        // Only a rise, and only once the new taint is saved. A new source at the same level says nothing new.
                        if (raised.State > current.State)
                            await NotifyTaintRaisedAsync(request, raised.State, cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The tool ran, but its result is not delivered: the session never saw content it could not record.
                await WriteAuditAsync(request, argsHash, start, ToolDispatchOutcome.Executed, _cancelledReason, CancellationToken.None);
                throw;
            }
            catch (Exception ex)
            {
                // Fail closed: a result whose taint cannot be recorded is withheld from the session.
                resultJson = _toolFailedResult;
                reason = $"taint_save_failed:{ex.GetType().Name}";
            }
        }

        // After-hooks (doc 80 section 6.4a). The taint above was raised from the real result, so a redaction never lowers it. A fault or a
        // Deny withholds the result; an Ask cannot hold back a call that already ran, so it withholds too.
        if (hooks is not null && failure is null && !reason.StartsWith("taint_save_failed", StringComparison.Ordinal))
        {
            var after = await EvaluateResultHooksAsync(hooks, request, context, decision, resultJson, cancellationToken);
            if (after.Withheld)
            {
                resultJson = _toolFailedResult;
                reason = $"hook_withheld:{after.HookId}:{after.Reason}";
            }
            else if (after.RedactedResult is not null)
            {
                resultJson = after.RedactedResult;
                reason = $"hook_redacted:{after.HookId ?? "chain"}";
            }
        }

        await WriteAuditAsync(request, argsHash, start, ToolDispatchOutcome.Executed, reason, cancellationToken);

        // A tool result in a GC clears that thread's ping-pong run (the agents are working, not just trading messages).
        if (loopGuard is not null && Guid.TryParse(request.GcId, out var resultGc))
            loopGuard.Check(new ToolResult(resultGc));
        return new ToolDispatchResult(ToolDispatchOutcome.Executed, resultJson);
    }

    // A tool trip belongs to the turn's trigger GC when there is one; otherwise it has no GC. The handler's failures never change the refusal.
    private async Task RecordLoopTripAsync(ToolDispatchRequest request, string kind, string reason, CancellationToken cancellationToken)
    {
        if (loopTrips is null)
            return;
        var gc = Guid.TryParse(request.GcId, out var parsed) ? parsed : LoopTrip.NoGc;
        try
        {
            await loopTrips.HandleAsync(new LoopTrip(gc, kind, reason, [request.AgentId]), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogTripRecordFailed(_log, ex, kind, request.AgentId);
        }
    }

    private static string HookReason(HookCallOutcome outcome) => $"hook:{outcome.HookId}:{outcome.Reason}";

    private static HookCallContext ToHookContext(ToolDispatchRequest request, DispatchContext context, PolicyDecision decision) => new(
        context.AgentId,
        request.SessionId,
        context.Tool,
        Capability: null,
        decision,
        context.Args,
        ArgLabels: _emptyLabels,
        context.Taint);

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> _emptyLabels = new Dictionary<string, IReadOnlySet<string>>();

    private static async Task<HookCallOutcome> EvaluateHooksAsync(IToolHookChain chain, ToolDispatchRequest request, DispatchContext context, PolicyDecision decision, CancellationToken cancellationToken)
    {
        try
        {
            return await chain.EvaluateCallAsync(ToHookContext(request, context, decision), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The chain turns hook faults into a Deny itself. A fault of the chain is the same: fail closed.
            return new HookCallOutcome(HookVerdict.Deny, "chain_fault:" + ex.GetType().Name, "tool-hook-chain", null);
        }
    }

    private static async Task<HookResultOutcome> EvaluateResultHooksAsync(IToolHookChain chain, ToolDispatchRequest request, DispatchContext context, PolicyDecision decision, string resultJson, CancellationToken cancellationToken)
    {
        try
        {
            return await chain.EvaluateResultAsync(new HookResultContext(ToHookContext(request, context, decision), resultJson), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new HookResultOutcome(true, "chain_fault:" + ex.GetType().Name, "tool-hook-chain");
        }
    }

    private async Task NotifyTaintRaisedAsync(ToolDispatchRequest request, TaintState level, CancellationToken cancellationToken)
    {
        if (taintListeners is null)
            return;

        var signal = new TaintRaised(request.AgentId.ToString("D"), request.SessionId, level, _time.GetUtcNow());
        foreach (var listener in taintListeners)
        {
            try
            {
                await listener.OnTaintRaisedAsync(signal, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogTaintListenerFailed(_log, ex, request.SessionId);
            }
        }
    }

    private async Task<VerifiedApproval?> FindGrantAsync(DispatchContext context, CancellationToken cancellationToken)
    {
        if (grants is null)
        {
            return null;
        }

        try
        {
            return await grants.FindGrantAsync(context, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail closed: a lookup that cannot answer is no grant.
            LogGrantFailed(_log, ex, "lookup", context.AgentId);
            return null;
        }
    }

    private PolicyDecision? TryProbe(DispatchContext context)
    {
        try
        {
            return _policy.Probe(context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task ConsumeGrantAsync(ToolDispatchRequest request, VerifiedApproval grant, CancellationToken cancellationToken)
    {
        try
        {
            await grants!.ConsumeAsync(grant.ApprovalId, _time.GetUtcNow(), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The call ran. A grant that stays unconsumed still expires, and the approval row shows it, so the result is not withheld.
            LogGrantFailed(_log, ex, "consume", request.AgentId.ToString("D"));
        }
    }

    /// <summary>Holds the call for the owner: files the request (one per hash), then returns PendingApproval. A filing failure never changes the verdict.</summary>
    private async Task<ToolDispatchResult> PendAsync(
        ToolDispatchRequest request,
        DispatchContext context,
        string argsHash,
        long start,
        string reason,
        ToolDenial denial,
        string? note,
        CancellationToken cancellationToken)
    {
        Guid? approvalId = null;
        if (grants is not null)
        {
            try
            {
                approvalId = await grants.FileAsync(
                    context,
                    new ApprovalFiling(Guid.TryParse(request.GcId, out var gc) ? gc : null, request.TurnId, note ?? reason),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogGrantFailed(_log, ex, "file", context.AgentId);
            }
        }

        return await StopAsync(request, argsHash, start, ToolDispatchOutcome.PendingApproval, reason, cancellationToken, denial, ApprovalFor(context, note), approvalId);
    }

    /// <summary>Writes the audit record for a call that did not run, then returns its result.</summary>
    private async Task<ToolDispatchResult> StopAsync(
        ToolDispatchRequest request,
        string argsHash,
        long start,
        ToolDispatchOutcome outcome,
        string reason,
        CancellationToken cancellationToken,
        ToolDenial? denial = null,
        (string Hash, string? Note)? approval = null,
        Guid? approvalId = null)
    {
        await WriteAuditAsync(request, argsHash, start, outcome, reason, cancellationToken, approvalId);
        return new ToolDispatchResult(outcome, Reason: reason, Denial: denial, ApprovalArgsHash: approval?.Hash, ApprovalNote: approval?.Note);
    }

    /// <summary>The hex dispatch hash of the call as it would run, for the approval filer. Null when the arguments cannot be hashed canonically.</summary>
    private static (string Hash, string? Note)? ApprovalFor(DispatchContext context, string? note)
    {
        try
        {
            return (Convert.ToHexStringLower(DispatchHash.Compute(context)), note);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private async Task WriteAuditAsync(
        ToolDispatchRequest request,
        string argsHash,
        long start,
        ToolDispatchOutcome outcome,
        string reason,
        CancellationToken cancellationToken,
        Guid? approvalId = null)
    {
        // Arguments are never logged, only their hash, so a secret in an argument cannot reach the audit trail.
        var payload = new JsonObject
        {
            ["agent_id"] = request.AgentId.ToString("D"),
            ["turn_id"] = request.TurnId.ToString("D"),
            ["session_id"] = request.SessionId.ToString("D"),
            ["tool"] = request.Call.Name,
            ["args_sha256"] = argsHash,
            ["outcome"] = outcome.ToString(),
            ["reason"] = reason,
            ["duration_ms"] = (long)_time.GetElapsedTime(start).TotalMilliseconds,
        };
        if (approvalId is { } id)
        {
            payload["approval_id"] = id.ToString("D");
        }

        await _auditLog.AppendAsync(
            new AuditEntry(_time.GetUtcNow(), $"agent:{request.AgentId:D}", _auditKind, payload.ToJsonString()),
            cancellationToken);
    }

    /// <summary>Parses the arguments as one JSON object. Anything else is malformed for a tool call.</summary>
    private static bool TryParseArguments(string json, out JsonElement args)
    {
        try
        {
            args = JsonElement.Parse(json);
            return args.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            args = default;
            return false;
        }
    }

    private static string HashArguments(string json) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    private static SessionRoles ToSessionRoles(TurnRole role) => role switch
    {
        TurnRole.Actor => SessionRoles.Actor,
        TurnRole.Reader => SessionRoles.Reader,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown turn role."),
    };
}

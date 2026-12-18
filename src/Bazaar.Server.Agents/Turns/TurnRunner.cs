using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Agents.SelfContext;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Freehand;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Agents.Turns.ToolResults;
using Bazaar.Server.Gateway;
using Bazaar.Server.Presence.Sources.Abstractions;
using Bazaar.Server.ThinkingGc;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.Turns;

/// <summary>
/// The turn loop over the model gateway seam (doc 06 "Turn loop", "Concurrency and recovery"). For one agent it takes the lease,
/// starts the turn, assembles context, then loops: call the model, persist the response, dispatch tool calls, append results.
/// It ends on a final message, a step cap, a token ceiling, the wall clock, an interrupt (cancellation), a gateway failure or a
/// lost lease. A final message is posted to the trigger GC. The inbox items are completed on a final message and released
/// otherwise. The lease is released last, and only if this holder still holds it.
/// </summary>
/// <remarks>
/// Every step is written as pending before its action and completed in place before the runner acts on its result, so a crash
/// leaves a record. A run that finds no lease returns <see cref="TurnEndReason.LeaseLost"/> with <see cref="TurnRunOutcome.TurnId"/>
/// set to <see cref="Guid.Empty"/>: no turn was started and no inbox item was touched. Cancellation during a run ends it as
/// <see cref="TurnEndReason.Interrupted"/>; cleanup then runs without the cancelled token. A post refused by a loop guard ends the
/// turn as <see cref="TurnEndReason.PostRefused"/> (failed, items released, not rethrown). An unexpected exception ends the turn as
/// failed, releases the items and lease, and is rethrown.
/// </remarks>
public sealed class TurnRunner : ITurnRunner, ITurnResumer
{
    private readonly ILeaseStore _leases;
    private readonly IInboxStore _inbox;
    private readonly ITurnStore _turns;
    private readonly ITurnStepStore _steps;
    private readonly IModelGateway _gateway;
    private readonly ITurnContextAssembler _assembler;
    private readonly IToolDispatcher _dispatcher;
    private readonly IAgentPostSink _posts;
    private readonly TimeProvider _time;
    private readonly TurnRunnerOptions _options;
    private readonly HashSet<string> _idempotent;
    private readonly HashSet<string> _concurrencySafe;
    private readonly IRunningTurnRegistrar? _running;
    private readonly TurnActivityReporter? _activity;
    private readonly IThinkingRecorder? _thinking;
    private readonly List<ITurnReplyTarget> _replyTargets;
    private readonly IAgentWakeGate? _killSwitch;
    private readonly ITurnPostLimitSource? _postLimit;
    private readonly ITurnInterruptGate? _interrupts;
    private readonly ITurnFaultInjector? _faults;
    private readonly ITurnNoticeSink? _notices;
    private readonly ITurnTokenBudget? _budget;
    private readonly ILogger? _logger;

    private readonly ISelfContextHost? _selfContext;

    private static readonly Action<ILogger, Guid, Guid, string, string, Exception?> _logModelCallFailed = LoggerMessage.Define<Guid, Guid, string, string>(
        LogLevel.Warning, new EventId(1, "ModelCallFailed"), "Model call failed for turn {TurnId} (agent {AgentId}, route '{Route}'): {Reason}");

    private static readonly Action<ILogger, Guid, Guid, TurnEndReason, string, Exception?> _logTurnNotCompleted = LoggerMessage.Define<Guid, Guid, TurnEndReason, string>(
        LogLevel.Warning, new EventId(2, "TurnNotCompleted"), "Turn {TurnId} (agent {AgentId}) ended as {Reason}: {Detail}");

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> _logTokenBudgetRecordFailed = LoggerMessage.Define<Guid, Guid, string>(
        LogLevel.Warning, new EventId(3, "TokenBudgetRecordFailed"), "Turn {TurnId} (agent {AgentId}) could not book its tokens against the quota: {Reason}");

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> _logTokenBudgetStop = LoggerMessage.Define<Guid, Guid, string>(
        LogLevel.Warning, new EventId(4, "TokenBudgetStop"), "Turn {TurnId} (agent {AgentId}) stopped: {Reason}");

    public TurnRunner(
        ILeaseStore leases,
        IInboxStore inbox,
        ITurnStore turns,
        ITurnStepStore steps,
        IModelGateway gateway,
        ITurnContextAssembler assembler,
        IToolDispatcher dispatcher,
        IAgentPostSink posts,
        TimeProvider time,
        TurnRunnerOptions options,
        IRunningTurnRegistrar? running = null,
        TurnActivityReporter? activity = null,
        IThinkingRecorder? thinking = null,
        IEnumerable<ITurnReplyTarget>? replyTargets = null,
        IAgentWakeGate? killSwitch = null,
        ITurnPostLimitSource? postLimit = null,
        ILogger<TurnRunner>? logger = null,
        ITurnInterruptGate? interrupts = null,
        ITurnFaultInjector? faults = null,
        ITurnNoticeSink? notices = null,
        ITurnTokenBudget? budget = null,
        ISelfContextHost? selfContext = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _leases = leases ?? throw new ArgumentNullException(nameof(leases));
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _turns = turns ?? throw new ArgumentNullException(nameof(turns));
        _steps = steps ?? throw new ArgumentNullException(nameof(steps));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _assembler = assembler ?? throw new ArgumentNullException(nameof(assembler));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _posts = posts ?? throw new ArgumentNullException(nameof(posts));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _options = options;
        _idempotent = new HashSet<string>(options.IdempotentTools, StringComparer.Ordinal);
        _concurrencySafe = new HashSet<string>(options.ConcurrencySafeTools, StringComparer.Ordinal);
        _running = running;
        _activity = activity;
        _thinking = thinking;
        _replyTargets = replyTargets?.ToList() ?? [];
        _killSwitch = killSwitch;
        _postLimit = postLimit;
        _logger = logger;
        _interrupts = interrupts;
        _faults = faults;
        _notices = notices;
        _budget = budget;
        _selfContext = selfContext;
    }

    public Task<TurnRunOutcome> RunAsync(TurnRunRequest request, CancellationToken cancellationToken) =>
        ClaimAndRunAsync(request, resumeTurnId: null, cancellationToken);

    /// <summary>
    /// The restart path: re-enters a turn that is still running. Completed model and tool steps are reused, and the model is
    /// called again only for the next step. Unfinished steps are settled as doc 06 gives. This is not on <see cref="ITurnRunner"/>;
    /// the host calls it. A turn that is not running, or that belongs to another agent, is rejected.
    /// </summary>
    public Task<TurnRunOutcome> ResumeAsync(Guid turnId, TurnRunRequest request, CancellationToken cancellationToken) =>
        ClaimAndRunAsync(request, turnId, cancellationToken);

    private async Task<TurnRunOutcome> ClaimAndRunAsync(TurnRunRequest request, Guid? resumeTurnId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Holder);
        // A blank route is valid: the gateway then resolves the agent's own policy default route (doc 05, per-agent routing).
        ArgumentNullException.ThrowIfNull(request.Route);
        if (ct.IsCancellationRequested)
            return NotStarted(TurnEndReason.Interrupted);

        try
        {
            if (!await _leases.TryAcquireAsync(request.AgentId, request.Holder, _options.LeaseDuration, ct).ConfigureAwait(false))
                return NotStarted(TurnEndReason.LeaseLost);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return NotStarted(TurnEndReason.Interrupted);
        }

        return await RunHeldAsync(request, resumeTurnId, ct).ConfigureAwait(false);
    }

    private async Task<TurnRunOutcome> RunHeldAsync(TurnRunRequest request, Guid? resumeTurnId, CancellationToken callerToken)
    {
        var run = new RunState(request, _time.GetUtcNow() + WallClockFor(request)) { Nudge = new RepeatNudge(request.Profile == HarnessProfile.Freehand ? 0 : _options.ToolResults.RepeatNudgeAt) };
        // The lease is kept alive from a heartbeat while a step runs (doc 06, "Slow turns and crashed turns"), so one slow model or tool call cannot lose it.
        // A heartbeat that finds the lease taken cancels this token, which ends the turn as LeaseLost.
        using var leaseToken = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        var ct = leaseToken.Token;
        using var stopHeartbeat = new CancellationTokenSource();
        var heartbeat = HeartbeatAsync(run, leaseToken, stopHeartbeat.Token);
        Exception? failure = null;
        try
        {
            await _inbox.ClaimByIdAsync(request.AgentId, request.Holder, request.InboxItemIds, ct).ConfigureAwait(false);
            if (resumeTurnId is { } existing)
            {
                await VerifyResumableAsync(existing, request, ct).ConfigureAwait(false);
                run.TurnId = existing;
                await SettleUnfinishedAsync(existing, ct).ConfigureAwait(false);
            }
            else
            {
                run.TurnId = await _turns.StartAsync(
                    new TurnStart(request.AgentId, request.SessionId, request.Role, request.WakeReason, request.ParentTurnId, request.Depth),
                    ct).ConfigureAwait(false);
            }

            await ReportAsync(run, TurnActivityKind.TurnStarted, null, ct).ConfigureAwait(false);

            // The lease is held and the turn exists: it is now a running turn (doc 06, "Running-turn registry").
            run.Registration = _running?.Register(new RunningTurnInfo(
                run.TurnId,
                request.AgentId,
                request.SessionId,
                request.Holder,
                request.ToolAllowlist,
                request.Depth,
                StepCapFor(request),
                request.TriggerGcId,
                request.TriggerGcSeq,
                request.Route));

            await LoadHistoryAsync(run, ct).ConfigureAwait(false);
            var plan = await _assembler.BuildAsync(
                new TurnContextRequest(
                    request.AgentId, run.TurnId, request.Role, request.WakeReason, request.InboxItemIds, request.TriggerGcId, request.TriggerGcSeq, request.InboxRefs)
                {
                    Profile = request.Profile,
                },
                ct).ConfigureAwait(false);
            if (resumeTurnId is null)
                await _turns.SetContextManifestAsync(run.TurnId, plan.ManifestJson, ct).ConfigureAwait(false);

            // A context with no messages cannot be answered: fail the turn without calling the model.
            if (plan.Messages.Count == 0)
            {
                run.Reason = TurnEndReason.GatewayFailed;
            }
            else
            {
                var messages = WithProfileText(request, plan.Messages);
                // The agent's editable working context (doc 06 "Harness profiles" item 4), when the turn is offered its tools.
                run.SelfContext = _selfContext?.Begin(new SelfContextStart(
                    request.AgentId, request.SessionId, run.TurnId, request.Profile == HarnessProfile.Freehand, request.ToolAllowlist, ProtectedContext.From(new ContextPlan(messages, plan.ManifestJson))));
                try
                {
                    run.Reason = await LoopAsync(run, messages, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (run.SelfContext is { } selfContext)
                        await selfContext.EndAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }

            // A turn whose lease was taken by someone else must not post: another holder owns the agent's wake now.
            if (run.LeaseTaken)
                run.Reason = TurnEndReason.LeaseLost;
            // A wake that came from a GC line (a mention or a DM) is answered by the model's words. A first response with no words and no
            // tool call answered nothing: ending it as a final message would post nothing and mark the item done, so the wake would be
            // lost. It fails like an empty gateway answer instead, so the item is released and the backoff applies (doc 06, step 8).
            if (run.Reason == TurnEndReason.FinalMessage && run.ModelResponses == 1 && run.Request.TriggerGcId is not null && string.IsNullOrWhiteSpace(run.Summary))
                run.Reason = TurnEndReason.GatewayFailed;
            // The kill switch is read again before the reply goes out (doc 15): a stop that landed while the model ran keeps the reply out.
            if (run.Reason == TurnEndReason.FinalMessage && IsStopped(run.Request.AgentId))
                run.Reason = TurnEndReason.Interrupted;
            if (run.Reason == TurnEndReason.FinalMessage)
                await PostFinalAsync(run, ct).ConfigureAwait(false);
            // Any other end is logged with its reason: a turn that never reached the model (empty context, kill switch, lost lease,
            // step cap, refused post) would otherwise leave only a failed turn row and no log line.
            if (run.Reason == TurnEndReason.TokenBudget && _logger is not null)
                _logTokenBudgetStop(_logger, run.TurnId, run.Request.AgentId, run.BudgetReason ?? "the token quota is used up", null);
            if (run.Reason is { } ended && ended is not (TurnEndReason.FinalMessage or TurnEndReason.Suspended) && _logger is not null)
                _logTurnNotCompleted(_logger, run.TurnId, run.Request.AgentId, ended, plan.Messages.Count == 0 ? "the assembled context had no messages" : $"{run.StepCount} step(s) run", null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Reason = run.LeaseTaken ? TurnEndReason.LeaseLost : TurnEndReason.Interrupted;
        }
        catch (TurnProcessKilledException)
        {
            // A simulated kill (fault injection): the process is gone, so nothing is settled, the lease and claims are not released
            // and no end is recorded. Only the in-process registration goes, as it would with the process.
            await stopHeartbeat.CancelAsync().ConfigureAwait(false);
            run.Registration?.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            failure = ex;
            if (_logger is not null)
                _logTurnNotCompleted(_logger, run.TurnId, request.AgentId, TurnEndReason.GatewayFailed, $"unexpected {ex.GetType().Name}: {ex.Message}", ex);
        }

        // The heartbeat stops before the lease is released, or it could renew a lease the end of this run has just let go of.
        await stopHeartbeat.CancelAsync().ConfigureAwait(false);
        await heartbeat.ConfigureAwait(false);

        // Whatever ended the run (final message, crash, lost lease, cancel), the turn stops being a running turn first, and always
        // before the lease is released.
        run.Registration?.Dispose();

        if (run.LeaseTaken)
        {
            // The heartbeat found the lease gone: another holder took it, or it lapsed and the recovery sweep owns this turn now. Either way the turn, its steps and its
            // claimed inbox items are settled by that recovery (doc 06, "Slow turns and crashed turns"). Settling them here too would throw on a step recovery already
            // abandoned, or end a turn that is no longer ours, so this run ends without touching them and without releasing a lease it no longer holds.
            try
            {
                await EndApprovalWaitAsync(run, CancellationToken.None).ConfigureAwait(false);
                await ReportAsync(run, TurnActivityKind.TurnEnded, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A report that cannot be written does not change how the run ended.
            }

            if (_logger is not null)
                _logTurnNotCompleted(_logger, run.TurnId, request.AgentId, TurnEndReason.LeaseLost, "the lease was taken or lapsed while the turn ran", null);
            return new TurnRunOutcome(run.TurnId, TurnEndReason.LeaseLost, run.Summary, run.StepCount);
        }

        try
        {
            // Cleanup runs without the caller's token: a cancelled run must still record its end and release its claims.
            await CommitAsync(run, request, failure is not null, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                // The turn is over, whatever ended it. Reported without the caller's token, like the rest of the cleanup.
                await EndApprovalWaitAsync(run, CancellationToken.None).ConfigureAwait(false);
                await ReportAsync(run, TurnActivityKind.TurnEnded, null, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await _leases.ReleaseAsync(request.AgentId, request.Holder, CancellationToken.None).ConfigureAwait(false);
            }
        }

        var outcome = new TurnRunOutcome(
            run.TurnId, failure is not null ? TurnEndReason.GatewayFailed : run.Reason ?? throw new InvalidOperationException("A run ended without a reason."), run.Summary, run.StepCount);
        // The lease is free now, so the gate may pop a served interrupt frame and re-enter the turn it suspended.
        await NotifyEndedAsync(request, outcome).ConfigureAwait(false);
        if (failure is not null)
            ExceptionDispatchInfo.Throw(failure);
        return outcome;
    }

    /// <summary>
    /// Renews the lease every third of its length until <paramref name="stop"/>. A renewal that finds the lease gone (expired and taken, or recovered) marks the run and cancels
    /// <paramref name="lease"/>, so the call in flight is dropped and nothing is posted. A renewal that fails on the database is tried again on the next tick: the lease only
    /// lapses if the outage outlasts it, and then a renewal returns false.
    /// </summary>
    private async Task HeartbeatAsync(RunState run, CancellationTokenSource lease, CancellationToken stop)
    {
        var every = _options.LeaseDuration / 3;
        if (every < TimeSpan.FromMilliseconds(50))
            every = TimeSpan.FromMilliseconds(50);
        using var timer = new PeriodicTimer(every, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                try
                {
                    if (await _leases.RenewAsync(run.Request.AgentId, run.Request.Holder, _options.LeaseDuration, stop).ConfigureAwait(false))
                        continue;
                    run.LeaseTaken = true;
                    await lease.CancelAsync().ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A database failure: the next tick tries again.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended.
        }
    }

    /// <summary>Reports one lifecycle event for the run's turn. A no-op with no reporter or before the turn exists.</summary>
    private ValueTask ReportAsync(RunState run, TurnActivityKind kind, string? toolName, CancellationToken ct) =>
        _activity is not null && run.TurnId != Guid.Empty
            ? _activity.ReportAsync(run.Request.AgentId, run.TurnId, run.Request.TriggerGcId, kind, toolName, ct)
            : ValueTask.CompletedTask;

    /// <summary>Tells the fault injector the run is at a step boundary. A no-op with none composed.</summary>
    private ValueTask AtBoundaryAsync(RunState run, TurnStepKind kind, TurnBoundaryPoint point, bool idempotent, string? toolName, CancellationToken ct) =>
        _faults is null
            ? ValueTask.CompletedTask
            : _faults.AtBoundaryAsync(new TurnBoundary(run.TurnId, kind, point, idempotent, toolName), ct);

    /// <summary>Ends an approval wait the run reported and has not yet ended.</summary>
    private async ValueTask EndApprovalWaitAsync(RunState run, CancellationToken ct)
    {
        if (!run.ApprovalWaiting)
            return;
        run.ApprovalWaiting = false;
        await ReportAsync(run, TurnActivityKind.ApprovalWaitEnded, null, ct).ConfigureAwait(false);
    }

    /// <summary>The loop of doc 06 step 4. Returns the reason the turn ended, with the final text in <see cref="RunState.Summary"/>.</summary>
    private async Task<TurnEndReason> LoopAsync(RunState run, List<ModelMessage> messages, CancellationToken ct)
    {
        var tools = OfferedTools(run.Request.Role, OfferedAllowlist(run.Request));
        while (true)
        {
            // Interrupts are checked at step boundaries (doc 06, "Concurrency and recovery").
            ct.ThrowIfCancellationRequested();
            if (_time.GetUtcNow() >= run.Deadline)
            {
                // A step that ended past the deadline is not thrown away unread (doc 06 "Harness profiles", item 5): the model gets one
                // last call, with no tools offered, to read the newest result and reply. Anything else past the deadline ends the turn.
                if (run.FinalReadGiven || messages.Count == 0 || messages[^1].Role != ModelRole.Tool)
                    return TurnEndReason.WallClock;
                run.FinalReadGiven = true;
                tools = [];
            }

            // A frame pushed while a tool ran, or while the model call finished, takes the agent here, before the next model call.
            if (run.ModelResponses > 0 && await TrySuspendAsync(run, ct).ConfigureAwait(false))
                return TurnEndReason.Suspended;

            ModelStepPayload response;
            var replayedModel = false;
            if (run.ReplayModel.TryDequeue(out var replayed))
            {
                response = replayed;
                replayedModel = true;
            }
            else
            {
                var stop = await BeforeNewStepAsync(run, ct).ConfigureAwait(false);
                if (stop is not null)
                    return stop.Value;
                // The history is compacted before the call once the prompt nears the window (doc 17, compaction trigger).
                if (HistoryCompactor.NeedsCompaction(messages, _options.ToolResults, CharQuarterTokenEstimator.Instance))
                    HistoryCompactor.Compact(messages, _options.ToolResults, CharQuarterTokenEstimator.Instance);
                var called = await CallModelWithOverflowRetryAsync(run, messages, tools, ct).ConfigureAwait(false);
                if (called is null)
                    return run.Overflowed ? TurnEndReason.ContextOverflow : TurnEndReason.GatewayFailed;
                response = called;
            }

            run.ModelResponses++;
            var used = TotalTokens(response.Usage);
            run.Tokens += used;
            // A response replayed from an earlier run of this turn was booked when it was first made.
            if (_budget is not null && !replayedModel)
                await RecordSpendAsync(run, used, ct).ConfigureAwait(false);
            // The past-deadline read offers no tools; a tool call in its answer is not run.
            if (run.FinalReadGiven && response.ToolCalls.Count > 0)
                return TurnEndReason.WallClock;
            if (response.ToolCalls.Count == 0)
            {
                run.Text.Append(response.Text);
                switch (response.StopReason)
                {
                    case StopReason.EndTurn or StopReason.ToolUse:
                        run.Summary = run.Text.ToString();
                        return TurnEndReason.FinalMessage;

                    case StopReason.MaxTokens:
                        // The answer was cut at the output limit. Ask for the rest; the step cap bounds how often that can happen.
                        messages.Add(new ModelMessage(ModelRole.Assistant, response.Text));
                        messages.Add(new ModelMessage(ModelRole.User, _continueMessage));
                        if (TokenCeilingFor(run.Request) is { } cutCeiling && run.Tokens >= cutCeiling)
                            return TurnEndReason.TokenCeiling;
                        continue;

                    default:
                        // A content filter or an unknown stop is not a final answer, so nothing is posted.
                        return TurnEndReason.GatewayFailed;
                }
            }

            // The history the model just saw is the one the agent may edit with context.replace; an accepted edit is applied after this step's results.
            if (run.SelfContext is { } selfContext)
            {
                await selfContext.RecordAsync(messages, ct).ConfigureAwait(false);
                run.RecordedCount = messages.Count;
            }

            messages.Add(new ModelMessage(ModelRole.Assistant, response.Text, ToolCalls: response.ToolCalls));
            if (TokenCeilingFor(run.Request) is { } ceiling && run.Tokens >= ceiling)
                return TurnEndReason.TokenCeiling;

            var calls = response.ToolCalls;
            for (var i = 0; i < calls.Count;)
            {
                ct.ThrowIfCancellationRequested();
                // Interrupts are checked between tools (doc 24 section 3). The calls not yet run stay unrun: the model's response is a stored
                // step, and the resumed turn replays it, reusing the completed tools and running the rest.
                if (await TrySuspendAsync(run, ct).ConfigureAwait(false))
                    return TurnEndReason.Suspended;

                // Adjacent concurrency-safe calls run together, up to MaxParallel; any other call runs alone, in the order given.
                var end = i;
                while (end < calls.Count && end - i < _options.ToolResults.MaxParallel && _concurrencySafe.Contains(calls[end].Name))
                    end++;
                if (end - i < 2)
                    end = i + 1;

                var (stop, contents) = end - i == 1
                    ? await RunSingleAsync(run, calls[i], ct).ConfigureAwait(false)
                    : await RunToolBatchAsync(run, calls.Skip(i).Take(end - i).ToArray(), ct).ConfigureAwait(false);
                if (stop is not null)
                    return stop.Value;
                // Results go back in call order, each with the advisory repeat nudge when the call repeated.
                for (var k = 0; k < contents.Count; k++)
                {
                    var call = calls[i + k];
                    var content = contents[k];
                    if (run.Nudge.Note(call.Name, call.ArgumentsJson) is { } nudge)
                        content = string.Concat(content, "\n\n", nudge);
                    if (_options.Meter && i + k == calls.Count - 1)
                        content = string.Concat(content, "\n\n", MeterLine(run, messages));
                    messages.Add(new ModelMessage(ModelRole.Tool, content, ToolCallId: call.Id));
                }

                i = end;
            }

            // An accepted context.replace takes the place of the history the model saw; this step's assistant message and results stay after it.
            if (run.SelfContext?.TakeReplacement() is { } replacement)
            {
                var tail = messages.Skip(run.RecordedCount).ToList();
                messages.Clear();
                messages.AddRange(replacement);
                messages.AddRange(tail);
            }
        }
    }

    /// <summary>Whether the kill switch denies this agent now. With no gate composed the turn runs, as in unit tests; the host composes one, and fails closed when no kill switch is registered.</summary>
    /// <summary>The coding tool during which the in-VM bazaar command can record steps of the turn.</summary>
    private const string _shellTool = "shell";

    private bool IsStopped(Guid agentId) => _killSwitch?.Check(agentId) is { Allowed: false };

    /// <summary>
    /// True when the agent's token quota has no room (doc 48 section 11). Asked before every new step, so a tool step after the quota filled also stops,
    /// not only a model call. With no budget composed (unit tests) nothing is checked; the host composes one. A budget that throws counts as no room: a quota
    /// that cannot be read never lets spending go on (doc 15, fail closed).
    /// </summary>
    private async Task<bool> TokenBudgetStopAsync(RunState run, CancellationToken ct)
    {
        if (_budget is null)
            return false;
        TurnBudgetDecision decision;
        try
        {
            decision = await _budget.CheckAsync(run.Request.AgentId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            decision = TurnBudgetDecision.Deny($"the token quota could not be read ({ex.GetType().Name})");
        }

        run.QuotaLeft = decision.Remaining;
        if (decision.Allowed)
            return false;
        run.BudgetReason = decision.Reason ?? "the token quota is used up";
        return true;
    }

    /// <summary>Checks the step cap and renews the lease before a new model or tool step. Null means the step may go ahead.</summary>
    private async Task<TurnEndReason?> BeforeNewStepAsync(RunState run, CancellationToken ct)
    {
        // The kill switch comes first (doc 15): a stopped agent makes no model or tool call. The turn ends Interrupted, a non-error
        // end that releases its inbox items, and nothing is posted.
        if (IsStopped(run.Request.AgentId))
            return TurnEndReason.Interrupted;
        if (run.StepCount >= StepCapFor(run.Request))
            return TurnEndReason.StepCap;
        if (await TokenBudgetStopAsync(run, ct).ConfigureAwait(false))
            return TurnEndReason.TokenBudget;
        var renewed = await _leases.RenewAsync(run.Request.AgentId, run.Request.Holder, _options.LeaseDuration, ct).ConfigureAwait(false);
        return renewed ? null : TurnEndReason.LeaseLost;
    }

    /// <summary>
    /// Calls the model, and on a context overflow compacts once and retries once (doc 17, compaction trigger and overflow retry). A
    /// second overflow, or an overflow with nothing left to clear, ends the call with <see cref="RunState.Overflowed"/> set: the turn
    /// fails with a typed reason and does not loop.
    /// </summary>
    private async Task<ModelStepPayload?> CallModelWithOverflowRetryAsync(
        RunState run, List<ModelMessage> messages, IReadOnlyList<ModelToolDefinition> tools, CancellationToken ct)
    {
        var payload = await CallModelOnceAsync(run, messages, tools, ct).ConfigureAwait(false);
        if (payload is not null || run.LastFailureCode != ModelFailureCodes.ContextOverflow)
            return payload;
        if (HistoryCompactor.Compact(messages, _options.ToolResults, CharQuarterTokenEstimator.Instance) == 0)
        {
            run.Overflowed = true;
            return null;
        }

        payload = await CallModelOnceAsync(run, messages, tools, ct).ConfigureAwait(false);
        run.Overflowed = payload is null && run.LastFailureCode == ModelFailureCodes.ContextOverflow;
        return payload;
    }

    /// <summary>
    /// Calls the model for one step: pending row, stream, then the completed response (or abandoned, on failure).
    /// Returns null when the call failed. The response is persisted before the runner acts on it.
    /// </summary>
    private async Task<ModelStepPayload?> CallModelOnceAsync(
        RunState run, List<ModelMessage> messages, IReadOnlyList<ModelToolDefinition> tools, CancellationToken ct)
    {
        var snapshot = messages.ToArray();
        var hash = TurnStepHash.ModelRequest(snapshot, tools);
        var reusedJson = await _steps.FindAbandonedModelResponseAsync(run.Request.AgentId, hash, ct).ConfigureAwait(false);
        await AtBoundaryAsync(run, TurnStepKind.Model, TurnBoundaryPoint.BeforeBegin, false, null, ct).ConfigureAwait(false);
        var n = await _steps.BeginAsync(run.TurnId, TurnStepKind.Model, hash, false, ct).ConfigureAwait(false);
        run.StepCount++;
        run.InFlight = new InFlight(n, TurnStepKind.Model, false);
        await AtBoundaryAsync(run, TurnStepKind.Model, TurnBoundaryPoint.AfterBegin, false, null, ct).ConfigureAwait(false);

        // A completed step with the same request hash from an abandoned turn of this agent is reused, so recovery does not
        // call the model twice for one request (doc 06, "Concurrency and recovery"). A stored response that cannot be read is
        // not reused: the model is called instead.
        if (reusedJson is not null && TryReadModelPayload(reusedJson) is { } reused)
        {
            await AtBoundaryAsync(run, TurnStepKind.Model, TurnBoundaryPoint.BeforeComplete, false, null, ct).ConfigureAwait(false);
            await CompleteStepAsync(run.TurnId, n, reusedJson, ct).ConfigureAwait(false);
            run.InFlight = null;
            await AtBoundaryAsync(run, TurnStepKind.Model, TurnBoundaryPoint.AfterComplete, false, null, ct).ConfigureAwait(false);
            run.ReusedSteps++;
            return reused;
        }

        var request = new ModelRequest(run.Request.AgentId.ToString(), run.Request.Route, snapshot, tools, TurnId: run.TurnId.ToString());
        var collector = new ModelResponseCollector();
        // The tool result that needed approval has gone back to the model, so the turn goes on.
        await EndApprovalWaitAsync(run, ct).ConfigureAwait(false);
        await ReportAsync(run, TurnActivityKind.ModelCallStarted, null, ct).ConfigureAwait(false);
        try
        {
            await foreach (var ev in _gateway.CallAsync(request, ct).ConfigureAwait(false))
            {
                if (ev is ModelEvent.Failure failure && _logger is not null)
                    _logModelCallFailed(_logger, run.TurnId, run.Request.AgentId, run.Request.Route, $"{failure.Code}: {failure.Message}", null);
                if (collector.Apply(ev))
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A stream exception is a gateway failure (doc 06 step 3). The step is marked unfinished below. The reason is logged,
            // because nothing else records why a turn ended in a gateway failure.
            if (_logger is not null)
                _logModelCallFailed(_logger, run.TurnId, run.Request.AgentId, run.Request.Route, ex.Message, ex);
            collector.Fail();
        }

        run.LastFailureCode = collector.Completed ? null : collector.FailureCode;
        var payload = collector.Completed ? collector.ToPayload() : null;
        // Reasoning is not part of the stored step. It goes to the Thinking GC when there is a recorder (doc 01, doc 06), even
        // when the stream then failed: what the model thought before the failure is still worth reading.
        await RecordThinkingAsync(run, ThinkingEntryKind.Reasoning, collector.Thinking, ct).ConfigureAwait(false);
        await AtBoundaryAsync(run, TurnStepKind.Model, TurnBoundaryPoint.BeforeComplete, false, null, ct).ConfigureAwait(false);
        if (payload is null)
        {
            await MarkUnfinishedAsync(run.TurnId, n, TurnStepStatus.Abandoned, ct).ConfigureAwait(false);
        }
        else
        {
            await CompleteStepAsync(run.TurnId, n, JsonSerializer.Serialize(payload, TurnRunnerJson.Default.ModelStepPayload), ct).ConfigureAwait(false);
        }

        run.InFlight = null;
        if (payload is not null)
            await AtBoundaryAsync(run, TurnStepKind.Model, TurnBoundaryPoint.AfterComplete, false, null, ct).ConfigureAwait(false);
        return payload;
    }

    /// <summary>
    /// Runs one tool call (doc 06 step 5). A completed step is reused and not dispatched again. An in-flight step that was not
    /// idempotent is never run again; the model is told it is unknown. Returns a stop reason, or the tool message content.
    /// </summary>
    private async Task<(TurnEndReason? Stop, IReadOnlyList<string> Contents)> RunSingleAsync(RunState run, ModelToolCall call, CancellationToken ct)
    {
        var (stop, content) = await RunToolAsync(run, call, ct).ConfigureAwait(false);
        return (stop, [content]);
    }

    /// <summary>
    /// Runs adjacent concurrency-safe calls together (doc 17, tool-result pipeline). Steps are recorded one by one in call order,
    /// the dispatches run in parallel, and the results are completed in call order. Each call goes through the dispatcher on its
    /// own, so policy, taint and approval checks run per call exactly as for a sequential call.
    /// </summary>
    private async Task<(TurnEndReason? Stop, IReadOnlyList<string> Contents)> RunToolBatchAsync(RunState run, ModelToolCall[] batch, CancellationToken ct)
    {
        var contents = new string?[batch.Length];
        var begun = new (int Index, int N, string Hash, bool Idempotent, Task<ToolDispatchResult> Task)?[batch.Length];
        for (var i = 0; i < batch.Length; i++)
        {
            var call = batch[i];
            var hash = TurnStepHash.ToolCall(run.ModelResponses, call);
            if (!run.ReplayTools.TryGetValue(hash, out var prior))
                prior = await _steps.FindAbandonedToolStepAsync(run.Request.AgentId, hash, ct).ConfigureAwait(false);
            if (prior is not null)
            {
                if (prior.Status == TurnStepStatus.Completed)
                {
                    var done = TurnRunnerJson.Read(prior.ResponseJson, TurnRunnerJson.Default.ToolStepPayload);
                    await RecordThinkingAsync(run, ThinkingEntryKind.Tool, $"Tool {call.Name}: {done.Outcome} (reused)", ct).ConfigureAwait(false);
                    contents[i] = ToolContent(done.Outcome, done.ResultJson, done.Reason);
                    continue;
                }

                if (prior.Status is not TurnStepStatus.Abandoned || !prior.Idempotent || !_idempotent.Contains(call.Name))
                {
                    contents[i] = _unknownContent;
                    continue;
                }
            }

            var stop = await BeforeNewStepAsync(run, ct).ConfigureAwait(false);
            if (stop is not null)
                return (stop, []);
            var idempotent = _idempotent.Contains(call.Name);
            var n = await _steps.BeginAsync(run.TurnId, TurnStepKind.Tool, hash, idempotent, ct).ConfigureAwait(false);
            run.StepCount++;
            var flight = new InFlight(n, TurnStepKind.Tool, idempotent);
            run.ParallelInFlight.Add(flight);
            var request = new ToolDispatchRequest(run.Request.AgentId, run.TurnId, run.Request.SessionId, run.Request.Role, call, idempotent, run.Request.ChainDepth, run.Request.TriggerGcId);
            await ReportAsync(run, TurnActivityKind.ToolStarted, call.Name, ct).ConfigureAwait(false);
            begun[i] = (i, n, hash, idempotent, _dispatcher.InvokeAsync(request, ct));
        }

        // Every dispatch settles before any result is handled, so an exception in one never abandons the others mid-flight.
        var started = begun.Where(b => b is not null).Select(b => b!.Value.Task).ToArray();
        try
        {
            await Task.WhenAll(started).ConfigureAwait(false);
        }
        catch
        {
            // The first failure is rethrown below, after the calls that finished have been recorded.
        }

        for (var i = 0; i < batch.Length; i++)
        {
            if (begun[i] is not { } b)
                continue;
            var call = batch[i];
            // A faulted or cancelled dispatch rethrows here. Steps not yet completed are settled by the commit.
            var result = await b.Task.ConfigureAwait(false);
            await ReportAsync(run, TurnActivityKind.ToolFinished, call.Name, ct).ConfigureAwait(false);
            if (result.Outcome == ToolDispatchOutcome.PendingApproval)
            {
                run.ApprovalWaiting = true;
                await ReportAsync(run, TurnActivityKind.ApprovalWaitStarted, null, ct).ConfigureAwait(false);
            }

            await CompleteStepAsync(
                run.TurnId, b.N, JsonSerializer.Serialize(new ToolStepPayload(call.Id, result.Outcome, result.ResultJson, result.Reason), TurnRunnerJson.Default.ToolStepPayload), ct)
                .ConfigureAwait(false);
            run.ParallelInFlight.RemoveAll(f => f.N == b.N);
            await RecordThinkingAsync(run, ThinkingEntryKind.Tool, $"Tool {call.Name}: {result.Outcome}", ct).ConfigureAwait(false);
            contents[i] = ToolContent(result.Outcome, result.ResultJson, result.Reason);
        }

        return (null, contents.Select(c => c!).ToArray());
    }

    private async Task<(TurnEndReason? Stop, string Content)> RunToolAsync(RunState run, ModelToolCall call, CancellationToken ct)
    {
        var hash = TurnStepHash.ToolCall(run.ModelResponses, call);
        // A step of this turn decides first; failing that, one an abandoned turn of the same agent left for the same call.
        if (!run.ReplayTools.TryGetValue(hash, out var prior))
            prior = await _steps.FindAbandonedToolStepAsync(run.Request.AgentId, hash, ct).ConfigureAwait(false);
        if (prior is not null)
        {
            if (prior.Status == TurnStepStatus.Completed)
            {
                var done = TurnRunnerJson.Read(prior.ResponseJson, TurnRunnerJson.Default.ToolStepPayload);
                await RecordThinkingAsync(run, ThinkingEntryKind.Tool, $"Tool {call.Name}: {done.Outcome} (reused)", ct).ConfigureAwait(false);
                return (null, ToolContent(done.Outcome, done.ResultJson, done.Reason));
            }

            if (prior.Status is not TurnStepStatus.Abandoned || !prior.Idempotent || !_idempotent.Contains(call.Name))
                return (null, _unknownContent);
            // An abandoned idempotent call is re-issued below.
        }

        var stop = await BeforeNewStepAsync(run, ct).ConfigureAwait(false);
        if (stop is not null)
            return (stop, string.Empty);

        var idempotent = _idempotent.Contains(call.Name);
        await AtBoundaryAsync(run, TurnStepKind.Tool, TurnBoundaryPoint.BeforeBegin, idempotent, call.Name, ct).ConfigureAwait(false);
        var n = await _steps.BeginAsync(run.TurnId, TurnStepKind.Tool, hash, idempotent, ct).ConfigureAwait(false);
        run.StepCount++;
        run.InFlight = new InFlight(n, TurnStepKind.Tool, idempotent);
        await AtBoundaryAsync(run, TurnStepKind.Tool, TurnBoundaryPoint.AfterBegin, idempotent, call.Name, ct).ConfigureAwait(false);

        var request = new ToolDispatchRequest(run.Request.AgentId, run.TurnId, run.Request.SessionId, run.Request.Role, call, idempotent, run.Request.ChainDepth, run.Request.TriggerGcId);
        await ReportAsync(run, TurnActivityKind.ToolStarted, call.Name, ct).ConfigureAwait(false);
        var result = await _dispatcher.InvokeAsync(request, ct).ConfigureAwait(false);
        await AtBoundaryAsync(run, TurnStepKind.Tool, TurnBoundaryPoint.BeforeComplete, idempotent, call.Name, ct).ConfigureAwait(false);
        await ReportAsync(run, TurnActivityKind.ToolFinished, call.Name, ct).ConfigureAwait(false);
        if (result.Outcome == ToolDispatchOutcome.PendingApproval)
        {
            // The dispatcher parked the call for the owner. The turn does not block on it: the model is told and the wait
            // ends when its next call starts or the turn ends.
            run.ApprovalWaiting = true;
            await ReportAsync(run, TurnActivityKind.ApprovalWaitStarted, null, ct).ConfigureAwait(false);
        }

        await CompleteStepAsync(
            run.TurnId, n, JsonSerializer.Serialize(new ToolStepPayload(call.Id, result.Outcome, result.ResultJson, result.Reason), TurnRunnerJson.Default.ToolStepPayload), ct)
            .ConfigureAwait(false);
        run.InFlight = null;
        if (call.Name == _shellTool)
        {
            // The in-VM bazaar command (doc 17 item 5) records its calls as tool steps of this turn while shell runs; count them toward the cap.
            run.StepCount = Math.Max(run.StepCount, (await _steps.ListAsync(run.TurnId, ct).ConfigureAwait(false)).Count);
        }

        await AtBoundaryAsync(run, TurnStepKind.Tool, TurnBoundaryPoint.AfterComplete, idempotent, call.Name, ct).ConfigureAwait(false);
        await RecordThinkingAsync(run, ThinkingEntryKind.Tool, $"Tool {call.Name}: {result.Outcome}", ct).ConfigureAwait(false);
        return (null, ToolContent(result.Outcome, result.ResultJson, result.Reason, result.Denial));
    }

    private async Task<string?> ResolveReplyGcAsync(TurnRunRequest request, CancellationToken ct)
    {
        foreach (var target in _replyTargets)
        {
            if (await target.ResolveGcAsync(request, ct).ConfigureAwait(false) is { } gc)
                return gc.ToString("D");
        }

        return null;
    }

    /// <summary>Doc 06 step 7: posts the final text to the trigger GC, once. A post already completed on this turn is not repeated.</summary>
    private async ValueTask<int?> ReadPostLimitAsync(CancellationToken ct)
    {
        if (_postLimit is null)
            return null;
        try
        {
            return await _postLimit.ReadMaxPostBytesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An unreadable setting must not lift the cap: the shipped default in TurnRunnerOptions applies.
            return null;
        }
    }

    private async Task PostFinalAsync(RunState run, CancellationToken ct)
    {
        var text = run.Summary;
        if (string.IsNullOrWhiteSpace(text) || run.PostDone)
            return;
        // A wake backed by a GC line replies there. A wake with none, such as a card assignment, asks the reply targets of the
        // components that own it; the first one that names a GC wins, and with none the turn posts nothing.
        var gcId = run.Request.TriggerGcId ?? await ResolveReplyGcAsync(run.Request, ct).ConfigureAwait(false);
        if (gcId is null)
            return;

        // An over-cap reply is refused before any step is recorded: nothing is posted and nothing is truncated (doc 06).
        var limit = (await ReadPostLimitAsync(ct).ConfigureAwait(false)) ?? _options.MaxPostBytes;
        if (Encoding.UTF8.GetByteCount(text) > limit)
        {
            run.Reason = TurnEndReason.PostRefused;
            return;
        }

        await AtBoundaryAsync(run, TurnStepKind.Post, TurnBoundaryPoint.BeforeBegin, false, null, ct).ConfigureAwait(false);
        var n = await _steps.BeginAsync(run.TurnId, TurnStepKind.Post, TurnStepHash.Post(gcId, text), false, ct).ConfigureAwait(false);
        run.StepCount++;
        run.InFlight = new InFlight(n, TurnStepKind.Post, false);
        await AtBoundaryAsync(run, TurnStepKind.Post, TurnBoundaryPoint.AfterBegin, false, null, ct).ConfigureAwait(false);
        await ReportAsync(run, TurnActivityKind.Drafting, null, ct).ConfigureAwait(false);
        try
        {
            await _posts.PostAsync(run.Request.AgentId, run.TurnId, gcId, text, new AgentPostOrigin(Guid.TryParse(run.Request.TriggerGcId, out var triggerGc) ? triggerGc : null, run.Request.TriggerGcSeq), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AgentPostRefusedException or AgentPostUnboundException)
        {
            // A refusal is raised before anything is appended, so the step is abandoned, not unknown. The turn ends refused.
            run.InFlight = null;
            await MarkUnfinishedAsync(run.TurnId, n, TurnStepStatus.Abandoned, ct).ConfigureAwait(false);
            run.Reason = TurnEndReason.PostRefused;
            return;
        }

        await AtBoundaryAsync(run, TurnStepKind.Post, TurnBoundaryPoint.BeforeComplete, false, null, ct).ConfigureAwait(false);
        await CompleteStepAsync(run.TurnId, n, JsonSerializer.Serialize(new PostStepPayload(gcId), TurnRunnerJson.Default.PostStepPayload), ct)
            .ConfigureAwait(false);
        run.InFlight = null;
        run.PostDone = true;
        await AtBoundaryAsync(run, TurnStepKind.Post, TurnBoundaryPoint.AfterComplete, false, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Doc 06 step 8. Settles a step still in flight, ends the turn (completed on a final message, failed otherwise) and settles the
    /// inbox items: completed on a final message, released to pending otherwise so a later wake can process them.
    /// </summary>
    private async Task CommitAsync(RunState run, TurnRunRequest request, bool failed, CancellationToken ct)
    {
        if (run.InFlight is { } flight)
        {
            run.InFlight = null;
            await MarkUnfinishedAsync(run.TurnId, flight.N, UnfinishedStatus(flight.Kind, flight.Idempotent), ct).ConfigureAwait(false);
        }

        foreach (var parallel in run.ParallelInFlight)
            await MarkUnfinishedAsync(run.TurnId, parallel.N, UnfinishedStatus(parallel.Kind, parallel.Idempotent), ct).ConfigureAwait(false);
        run.ParallelInFlight.Clear();

        // A suspended turn is not over: it stays running with its inbox claims, so the frame's pop can re-enter it (doc 24 section 3).
        if (run.Reason == TurnEndReason.Suspended && !failed)
        {
            await RecordThinkingAsync(run, ThinkingEntryKind.TurnEnd, "Turn suspended by an interrupt; it resumes when the interrupt ends.", ct).ConfigureAwait(false);
            return;
        }

        var completed = run.Reason == TurnEndReason.FinalMessage && !failed;
        if (run.TurnId != Guid.Empty)
            await _turns.EndAsync(run.TurnId, completed ? TurnStatus.Completed : TurnStatus.Failed, ct).ConfigureAwait(false);

        if (completed)
            await _inbox.CompleteAsync(request.Holder, request.InboxItemIds, ct).ConfigureAwait(false);
        else
            await _inbox.ReleaseAsync(request.Holder, ct).ConfigureAwait(false);

        if (run.TurnId != Guid.Empty)
            await RecordThinkingAsync(
                run, ThinkingEntryKind.TurnEnd, completed ? "Turn completed with a final message." : $"Turn failed: {run.Reason?.ToString() ?? "error"}.", ct)
                .ConfigureAwait(false);
    }

    private static ModelStepPayload? TryReadModelPayload(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, TurnRunnerJson.Default.ModelStepPayload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes one entry to the agent's Thinking GC. Skipped with no recorder, no working GC or blank text. A recorder failure is
    /// swallowed so a turn is never lost to its own diary; an external cancel still reaches the caller.
    /// </summary>
    private async Task RecordThinkingAsync(RunState run, ThinkingEntryKind kind, string? text, CancellationToken ct)
    {
        if (_thinking is null || run.TurnId == Guid.Empty || run.Request.TriggerGcId is null || string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            await _thinking.RecordAsync(
                new ThinkingEntry(run.Request.AgentId, run.TurnId, run.Request.TriggerGcId, ++run.ThinkingOrdinal, kind, text), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The turn's own state is already durable; the entry is idempotent and a later turn does not depend on it.
        }
    }

    /// <summary>
    /// Asks the interrupt gate for a pending frame and, when there is one, records this turn as suspended for it. Only a top-level turn
    /// is suspended; a subagent turn never is. A gate that throws is logged and the turn goes on: an interrupt must not fail a turn.
    /// </summary>
    private async Task<bool> TrySuspendAsync(RunState run, CancellationToken ct)
    {
        if (_interrupts is null || run.Request.ParentTurnId is not null || run.TurnId == Guid.Empty)
            return false;
        try
        {
            if (await _interrupts.PollAsync(run.Request, run.TurnId, ct).ConfigureAwait(false) is not { } signal)
                return false;
            return await _interrupts.SuspendAsync(run.Request, run.TurnId, signal, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_logger is not null)
                _logInterruptGateFailed(_logger, run.TurnId, run.Request.AgentId, ex.Message, ex);
            return false;
        }
    }

    /// <summary>Tells the gate a top-level turn has ended. Never throws: the turn's own outcome is already settled.</summary>
    private async Task NotifyEndedAsync(TurnRunRequest request, TurnRunOutcome outcome)
    {
        if (_interrupts is null || request.ParentTurnId is not null || outcome.TurnId == Guid.Empty)
            return;
        try
        {
            await _interrupts.EndedAsync(request, outcome, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
                _logInterruptGateFailed(_logger, outcome.TurnId, request.AgentId, ex.Message, ex);
        }
    }

    private static readonly Action<ILogger, Guid, Guid, string, Exception?> _logInterruptGateFailed = LoggerMessage.Define<Guid, Guid, string>(
        LogLevel.Warning, new EventId(3, "InterruptGateFailed"), "The interrupt gate failed for turn {TurnId} (agent {AgentId}): {Reason}");

    /// <summary>Checks that a resumed turn exists, belongs to this agent and is still running.</summary>
    private async Task VerifyResumableAsync(Guid turnId, TurnRunRequest request, CancellationToken ct)
    {
        var turn = await _turns.GetAsync(turnId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Turn '{turnId}' does not exist.");
        if (turn.AgentId != request.AgentId)
            throw new InvalidOperationException($"Turn '{turnId}' belongs to another agent.");
        if (turn.Status != TurnStatus.Running)
        {
            // The turn ended before it finished (recovery abandoned it, or it failed): it cannot be resumed, so the task is told (doc 06).
            if (_notices is not null)
                await _notices.NoticeAsync(new TurnNotice(request.AgentId, turn.SessionId, turnId, request.TriggerGcId, TurnNoticeReasons.UnfinishedAtResume), ct).ConfigureAwait(false);
            throw new InvalidOperationException($"Turn '{turnId}' is {turn.Status}; only a running turn can resume.");
        }
    }

    /// <summary>Settles steps the crashed run left pending, with the restart rule of doc 06.</summary>
    private async Task SettleUnfinishedAsync(Guid turnId, CancellationToken ct)
    {
        foreach (var step in await _steps.ListAsync(turnId, ct).ConfigureAwait(false))
        {
            if (step.Status == TurnStepStatus.Pending)
                await MarkUnfinishedAsync(turnId, step.N, UnfinishedStatus(step.Kind, step.Idempotent), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Reads the steps of this turn so a resumed run can reuse them. A new turn has none.</summary>
    private async Task LoadHistoryAsync(RunState run, CancellationToken ct)
    {
        var history = await _steps.ListAsync(run.TurnId, ct).ConfigureAwait(false);
        run.StepCount = history.Count;
        foreach (var step in history)
        {
            switch (step.Kind)
            {
                case TurnStepKind.Model when step.Status == TurnStepStatus.Completed:
                    run.ReplayModel.Enqueue(TurnRunnerJson.Read(step.ResponseJson, TurnRunnerJson.Default.ModelStepPayload));
                    break;
                case TurnStepKind.Tool:
                    // History is in step order, so the latest step for a hash wins.
                    run.ReplayTools[step.RequestHash] = step;
                    break;
                case TurnStepKind.Post when step.Status == TurnStepStatus.Completed:
                    run.PostDone = true;
                    break;
            }
        }
    }

    private async Task CompleteStepAsync(Guid turnId, int n, string responseJson, CancellationToken ct)
    {
        if (!await _steps.CompleteAsync(turnId, n, responseJson, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"Step {n} of turn '{turnId}' is no longer pending.");
    }

    private async Task MarkUnfinishedAsync(Guid turnId, int n, TurnStepStatus status, CancellationToken ct)
    {
        if (!await _steps.MarkUnfinishedAsync(turnId, n, status, ct).ConfigureAwait(false))
            throw new InvalidOperationException($"Step {n} of turn '{turnId}' is no longer pending.");
    }

    /// <summary>The allowlist a turn is offered: the freehand profile drops the file tools the shell replaces (doc 17 "Freehand profile", item 2).</summary>
    private static IReadOnlyList<string> OfferedAllowlist(TurnRunRequest request) =>
        request.Profile == HarnessProfile.Freehand ? FreehandToolOffer.Filter(request.ToolAllowlist) : request.ToolAllowlist;

    /// <summary>
    /// The messages the loop starts with. A freehand turn gets the fixed runtime description (doc 06 "Harness profiles", item 3) appended to
    /// the System message, so the section stays one protected prefix and the manifest still lines up. A guided turn is returned as assembled.
    /// </summary>
    private static List<ModelMessage> WithProfileText(TurnRunRequest request, IReadOnlyList<ModelMessage> assembled)
    {
        var messages = assembled.ToList();
        if (request.Profile != HarnessProfile.Freehand || request.Role == TurnRole.Reader)
            return messages;
        var text = FreehandRuntimeText.For(FreehandToolOffer.OffersContextTools(OfferedAllowlist(request)));
        if (messages.Count > 0 && messages[0].Role == ModelRole.System)
            messages[0] = messages[0] with { Text = string.Concat(messages[0].Text, "\n\n", text) };
        else
            messages.Insert(0, new ModelMessage(ModelRole.System, text));
        return messages;
    }

    /// <summary>The catalogue entries the allowlist names. A reader turn is offered none (doc 06 "Tools").</summary>
    private IReadOnlyList<ModelToolDefinition> OfferedTools(TurnRole role, IReadOnlyList<string> allowlist) =>
        TurnToolOffer.Select(role, _options.ToolCatalogue, allowlist);

    /// <summary>What a step still pending when a run stops becomes (doc 06): a model call or an idempotent tool is abandoned and may be re-issued.</summary>
    private static TurnStepStatus UnfinishedStatus(TurnStepKind kind, bool idempotent) =>
        kind == TurnStepKind.Model || (kind == TurnStepKind.Tool && idempotent) ? TurnStepStatus.Abandoned : TurnStepStatus.Unknown;

    /// <summary>
    /// Books a model call's tokens against the agent's quota. The call already happened, so a failure to book is logged and the turn goes on; the
    /// next check still reads whatever was booked, and a store that cannot be read denies it.
    /// </summary>
    private async Task RecordSpendAsync(RunState run, long tokens, CancellationToken ct)
    {
        if (_budget is null || tokens <= 0)
            return;
        try
        {
            await _budget.RecordAsync(run.Request.AgentId, tokens, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_logger is not null)
                _logTokenBudgetRecordFailed(_logger, run.TurnId, run.Request.AgentId, ex.Message, ex);
        }
    }

    private static long TotalTokens(GatewayTokenUsage usage) =>
        usage.Input + usage.CacheWrite5m + usage.CacheWrite1h + usage.CacheRead + usage.Output + usage.Thinking;

    private static string ToolContent(ToolDispatchOutcome outcome, string? resultJson, string? reason, ToolDenial? denial = null) => outcome switch
    {
        ToolDispatchOutcome.Executed => resultJson ?? "null",
        ToolDispatchOutcome.Denied when denial is not null => ToolStepPlanner.DenialJson("denied", denial),
        ToolDispatchOutcome.Denied => reason is null
            ? "The tool call was denied by policy and did not run."
            : $"The tool call was denied by policy and did not run: {reason}",
        ToolDispatchOutcome.PendingApproval when denial is not null => ToolStepPlanner.DenialJson("pending_approval", denial),
        ToolDispatchOutcome.PendingApproval => "The tool call needs owner approval and did not run.",
        ToolDispatchOutcome.Unknown => _unknownContent,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown tool dispatch outcome."),
    };

    /// <summary>The user message sent when the model stops at its output limit, so it continues the same answer.</summary>
    private const string _continueMessage = "Continue from where you stopped.";

    private const string _unknownContent =
        "The tool call was in flight when the runtime restarted and is not idempotent, so it was not run again. " +
        "Whether it took effect is unknown; do not assume it succeeded or failed.";

    /// <summary>An override lowers the step ceiling for one run only; it never raises the configured cap.</summary>
    private int StepCapFor(TurnRunRequest request)
    {
        var configured = request.Profile == HarnessProfile.Freehand ? _options.FreehandStepCap : _options.StepCap;
        return request.StepCapOverride is { } cap ? Math.Min(cap, configured) : configured;
    }

    /// <summary>A freehand turn runs up to its own longer clock (doc 06 "Harness profiles", item 5).</summary>
    private TimeSpan WallClockFor(TurnRunRequest request) =>
        request.Profile == HarnessProfile.Freehand ? _options.FreehandWallClock : _options.WallClock;

    /// <summary>A freehand turn has no per-turn token ceiling: the agent's token quota is its budget (doc 06 "Harness profiles", item 5).</summary>
    private long? TokenCeilingFor(TurnRunRequest request) =>
        request.Profile == HarnessProfile.Freehand ? null : _options.TokenCeiling;

    /// <summary>
    /// The per-step meter (doc 06 "Harness profiles", item 1): one server-authored line of facts after a step's last tool result, so the model
    /// can see where it stands. Tokens only, never money (Resource Economy is REJECTED). It says nothing about what to do.
    /// </summary>
    private string MeterLine(RunState run, IReadOnlyList<ModelMessage> messages)
    {
        var now = _time.GetUtcNow();
        var elapsed = now - (run.Deadline - WallClockFor(run.Request));
        var left = run.Deadline - now;
        var line = new StringBuilder(160);
        line.Append(CultureInfo.InvariantCulture, $"[bazaar] step {run.StepCount}/{StepCapFor(run.Request)}");
        line.Append(CultureInfo.InvariantCulture, $" | context ~{HistoryCompactor.EstimateTokens(messages, CharQuarterTokenEstimator.Instance)} tokens");
        if (TokenCeilingFor(run.Request) is { } ceiling)
            line.Append(CultureInfo.InvariantCulture, $" | turn {run.Tokens} of {ceiling} tokens");
        else
            line.Append(CultureInfo.InvariantCulture, $" | turn {run.Tokens} tokens");
        if (run.QuotaLeft is { } quota)
            line.Append(CultureInfo.InvariantCulture, $" | quota left {quota} tokens");
        line.Append(CultureInfo.InvariantCulture, $" | {Math.Max(0, (int)elapsed.TotalMinutes)} min elapsed, {Math.Max(0, (int)left.TotalMinutes)} min left");
        return line.ToString();
    }

    private static TurnRunOutcome NotStarted(TurnEndReason reason) => new(Guid.Empty, reason, null, 0);

    /// <summary>The state of one run: the turn, counters, the replay queues and the step in flight.</summary>
    private sealed class RunState(TurnRunRequest request, DateTimeOffset deadline)
    {
        public TurnRunRequest Request { get; } = request;
        public DateTimeOffset Deadline { get; } = deadline;
        public Guid TurnId { get; set; }

        /// <summary>Set by the lease heartbeat when its renewal found the lease taken by another holder.</summary>
        public volatile bool LeaseTaken;
        public int StepCount { get; set; }
        public int ModelResponses { get; set; }
        public int ReusedSteps { get; set; }
        public long Tokens { get; set; }

        /// <summary>Why the token quota stopped the turn, when it did.</summary>
        public string? BudgetReason { get; set; }

        /// <summary>Tokens left in the tightest quota window at the last check, when the budget reported it. Shown on the meter.</summary>
        public long? QuotaLeft { get; set; }

        /// <summary>True once the past-deadline read of the newest tool result was given; a second one is never given.</summary>
        public bool FinalReadGiven { get; set; }
        public string? Summary { get; set; }

        /// <summary>The answer so far, across continuations after an output-limit stop.</summary>
        public StringBuilder Text { get; } = new();


        /// <summary>Entries written to the Thinking GC so far; the next entry's ordinal is this plus one.</summary>
        public int ThinkingOrdinal { get; set; }
        public TurnEndReason? Reason { get; set; }
        public bool PostDone { get; set; }

        /// <summary>True between an approval wait reported as started and its end.</summary>
        public bool ApprovalWaiting { get; set; }
        public InFlight? InFlight { get; set; }

        /// <summary>Tool steps of a parallel batch that were begun and not yet completed. Settled at commit like <see cref="InFlight"/>.</summary>
        public List<InFlight> ParallelInFlight { get; } = [];

        /// <summary>The advisory repeat nudge for this run's calls, in the order they were made.</summary>
        public RepeatNudge Nudge { get; set; } = new(0);

        /// <summary>The failure code of the last model call that failed, or null.</summary>
        public string? LastFailureCode { get; set; }

        /// <summary>True when the model overflowed its context and the one compaction and retry did not cure it.</summary>
        public bool Overflowed { get; set; }
        public IDisposable? Registration { get; set; }

        /// <summary>Completed model responses of an earlier run of this turn, in order. Each is used before the gateway is called.</summary>
        public Queue<ModelStepPayload> ReplayModel { get; } = new();

        /// <summary>The turn's editable working context, or null when it has none.</summary>
        public ISelfContextTurn? SelfContext { get; set; }

        /// <summary>How many messages were recorded for <see cref="SelfContext"/> at the last model call.</summary>
        public int RecordedCount { get; set; }

        /// <summary>Tool steps of this turn by request hash, latest step per hash.</summary>
        public Dictionary<string, TurnStepRecord> ReplayTools { get; } = new(StringComparer.Ordinal);
    }

    private readonly record struct InFlight(int N, TurnStepKind Kind, bool Idempotent);

    /// <summary>Folds gateway events into one response. A Done ends the call; a failure or a missing Done leaves it incomplete.</summary>
    private sealed class ModelResponseCollector
    {
        private readonly StringBuilder _text = new();
        private readonly List<PendingCall> _calls = [];
        private readonly StringBuilder _thinking = new();
        private GatewayTokenUsage? _usage;
        private StopReason _stop = StopReason.Other;
        private string? _servedModel;
        private bool _done;
        private bool _failed;

        /// <summary>The code of the gateway failure that ended the stream, or null.</summary>
        public string? FailureCode { get; private set; }

        public bool Completed => _done && !_failed;

        /// <summary>The reasoning text read so far.</summary>
        public string Thinking => _thinking.ToString();

        /// <summary>Applies one event. Returns true when the stream is over.</summary>
        public bool Apply(ModelEvent ev)
        {
            switch (ev)
            {
                case ModelEvent.TextDelta text:
                    // The step response is stored as jsonb, which cannot hold NUL: a response carrying one is a bad upstream
                    // response, not a server fault.
                    if (HasNul(text.Text))
                        return FailBadText();
                    _text.Append(text.Text);
                    return false;
                case ModelEvent.ToolCallStart start:
                    if (HasNul(start.CallId) || HasNul(start.Name) || HasNul(start.ProviderData))
                        return FailBadText();
                    _calls.Add(new PendingCall(start.CallId, start.Name, start.ProviderData));
                    return false;
                case ModelEvent.ToolCallArgsDelta args:
                    var call = _calls.Find(c => c.Id == args.CallId);
                    if (call is null)
                    {
                        _failed = true;
                        return true;
                    }

                    if (HasNul(args.ArgumentsFragment))
                        return FailBadText();
                    call.Arguments.Append(args.ArgumentsFragment);
                    return false;
                case ModelEvent.UsageReported usage:
                    _usage = usage.Usage;
                    return false;
                case ModelEvent.ThinkingDelta thinking:
                    _thinking.Append(thinking.Text);
                    return false;
                case ModelEvent.Failure failure:
                    _failed = true;
                    FailureCode = failure.Code;
                    return true;
                case ModelEvent.Done done:
                    if (HasNul(done.ServedModel))
                        return FailBadText();
                    _done = true;
                    _stop = done.StopReason;
                    _servedModel = done.ServedModel;
                    return true;
                default:
                    // Thinking deltas count toward usage; tool-call ends and warnings need no action here.
                    return false;
            }
        }

        public void Fail() => _failed = true;

        private static bool HasNul(string? value) => value is not null && value.Contains('\0');

        private bool FailBadText()
        {
            _failed = true;
            return true;
        }

        public ModelStepPayload ToPayload() => new(
            _text.ToString(),
            _calls.Select(c => new ModelToolCall(c.Id, c.Name, c.Arguments.ToString(), c.ProviderData)).ToArray(),
            _usage ?? new GatewayTokenUsage(0, 0, 0, 0, 0, 0),
            _stop,
            _servedModel ?? string.Empty);

        private sealed record PendingCall(string Id, string Name, string? ProviderData)
        {
            public StringBuilder Arguments { get; } = new();
        }
    }
}

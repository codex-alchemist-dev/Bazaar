using System.Collections.Concurrent;
using Bazaar.Server.Agents.LoopGuard;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Start;
using Bazaar.Server.WorkLife;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Agents.Scheduling;

/// <summary>
/// The first <see cref="IAgentScheduler"/>: a plain pass over the Postgres inbox (doc 06, "Base choice"). Each pass reads the
/// agents with due work, checks the loop guard for each one, and starts one turn per agent through <see cref="TurnStarter"/>.
/// Agents run concurrently up to <see cref="AgentSchedulerOptions.MaxConcurrentTurns"/>. The pass claims nothing itself: the
/// runner claims the items it is given.
/// </summary>
/// <remarks>
/// Every turn gets a fresh version 7 session id. <see cref="Turns.Start.TurnStarter"/> replaces it with the card's session when the
/// wake names a card, so taint carries across the turns of one task and nowhere else (doc 06, "Session key"; doc 15).
/// An agent the kill switch denies (<see cref="IAgentWakeGate"/>) is skipped before the guard is asked, and its items stay pending.
/// So is an agent the work-life simulation holds back (<see cref="IAgentAvailabilityReader"/>: off shift, on a break, on vacation, or
/// blocked by a provider limit, doc 09; doc 06, "Lifecycle"); it keeps its inbox items and is woken when it is available again.
/// With no reader registered, the host has no work-life simulation and every agent counts as available.
/// An agent the guard trips is skipped, and its items stay pending. The guard counts every wake it is asked about, so a
/// tripped agent is not asked about again until <see cref="AgentSchedulerOptions.GuardTripBackoff"/> has passed; asking on
/// every pass would keep its wake count over the limit for good. The backoff is kept in memory and is lost on restart.
/// A turn whose lease is held elsewhere
/// (<see cref="TurnEndReason.LeaseLost"/>) is counted as a lease skip, not an error. One agent's failure is logged and counted;
/// it does not stop the other agents. Cancellation of the pass token stops the pass.
/// A pass returns only after every turn it started has ended, but passes may overlap (see <see cref="AgentSchedulerService"/>): an agent
/// with a turn still running is skipped by every later pass, and the running turns of all passes share one limit of
/// <see cref="AgentSchedulerOptions.MaxConcurrentTurns"/>. So one slow turn holds only its own agent (doc 06, "Slow turns and crashed turns").
/// </remarks>
public sealed partial class InboxAgentScheduler(
    IDueAgentReader dueAgents,
    TurnStarter turns,
    ILoopGuard guard,
    IAgentToolGrants grants,
    AgentSchedulerOptions options,
    TimeProvider time,
    ILogger<InboxAgentScheduler> logger,
    IAgentWakeGate? wakeGate = null,
    IAgentAvailabilityReader? availability = null,
    IEnumerable<IAsyncAgentWakeGate>? asyncGates = null,
    Bazaar.LoopGuard.Abstractions.ILoopTripHandler? trips = null,
    IAgentLastGcSource? lastGc = null) : IAgentScheduler
{
    private readonly Bazaar.LoopGuard.Abstractions.ILoopTripHandler? _trips = trips;
    private readonly IAsyncAgentWakeGate[] _asyncGates = asyncGates?.ToArray() ?? [];
    private readonly IAgentWakeGate? _wakeGate = wakeGate;
    private readonly IAgentAvailabilityReader? _availability = availability;
    private readonly IDueAgentReader _dueAgents = dueAgents;
    private readonly IAgentToolGrants _grants = grants;
    private readonly TurnStarter _turns = turns;
    private readonly ILoopGuard _guard = guard;
    private readonly AgentSchedulerOptions _options = options;
    private readonly TimeProvider _time = time;
    private readonly ConcurrentDictionary<Guid, byte> _inFlight = new();
    private readonly object _slotsGate = new();
    private SemaphoreSlim? _slots;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _guardHoldUntil = new();
    private readonly ConcurrentDictionary<Guid, int> _gatewayFailuresInARow = new();
    private readonly ILogger<InboxAgentScheduler> _logger = logger;

    /// <inheritdoc />
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public async Task<AgentSchedulerPass> RunOnceAsync(CancellationToken ct)
    {
        _options.Validate();

        // An agent whose turn is still running stays due until the turn takes its items, so the oldest due agents are the slow ones. Looking
        // past them keeps one slow turn (or several) from hiding every agent behind it from the pass (head-of-line, weekly audit Y6).
        var running = _inFlight.Count;
        var peeked = await _dueAgents.PeekDueAgentsAsync(_options.MaxAgentsPerPass + running + 1, ct).ConfigureAwait(false);
        var ready = peeked.Where(a => !_inFlight.ContainsKey(a.AgentId)).ToList();
        var due = ready.Take(_options.MaxAgentsPerPass).ToList();
        var backlog = ready.Count - due.Count;
        if (due.Count == 0)
            return AgentSchedulerPass.Empty with { DueBacklog = backlog, AgentsInFlight = running };

        var tally = new Tally();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = _options.MaxConcurrentTurns, CancellationToken = ct };
        await Parallel.ForEachAsync(due, parallel, (agent, token) => WakeAsync(agent.AgentId, tally, token)).ConfigureAwait(false);

        return tally.ToPass(due.Count) with { DueBacklog = backlog, AgentsInFlight = _inFlight.Count };
    }

    /// <summary>The running-turn limit shared by every pass, sized from the options the first pass saw.</summary>
    private SemaphoreSlim Slots()
    {
        lock (_slotsGate)
            return _slots ??= new SemaphoreSlim(_options.MaxConcurrentTurns, _options.MaxConcurrentTurns);
    }

    /// <summary>Checks the guard for one agent and starts its turn. Never throws except for cancellation of the pass.</summary>
    // A wake trip has no GC (PROPOSED, doc 06 "Loop guards"): the handler writes guard_event with a null GC and admits the agent to the
    // Psych Ward, and posts no notice. A handler that fails never changes the outcome; the agent is held either way.
    private async Task RecordTripAsync(Guid agentId, GuardVerdict verdict, CancellationToken ct)
    {
        if (_trips is null || verdict.Kind is not { } kind)
            return;
        try
        {
            // The notice goes to the GC the agent was last woken in (owner, 2026-12-12); an agent never woken by a GC line has none.
            var gc = lastGc is null ? null : await lastGc.LastGcAsync(agentId, ct).ConfigureAwait(false);
            await _trips.HandleAsync(
                new Bazaar.LoopGuard.Abstractions.LoopTrip(gc ?? Bazaar.LoopGuard.Abstractions.LoopTrip.NoGc, Turns.Posting.GcAgentPostSink.GuardKindName(kind), verdict.Reason, [agentId]),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogTripRecordFailed(_logger, ex, agentId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Recording the wake trip of agent {AgentId} failed")]
    private static partial void LogTripRecordFailed(ILogger logger, Exception exception, Guid agentId);

    private async ValueTask WakeAsync(Guid agentId, Tally tally, CancellationToken ct)
    {
        // An earlier pass is still running this agent's turn: it is busy, not due. Its items stay as they are.
        if (!_inFlight.TryAdd(agentId, 0))
        {
            Interlocked.Increment(ref tally.SkippedLeaseNotAcquired);
            return;
        }

        try
        {
            var now = _time.GetUtcNow();
            if (_guardHoldUntil.TryGetValue(agentId, out var holdUntil))
            {
                if (now < holdUntil)
                {
                    Interlocked.Increment(ref tally.SkippedByGuard);
                    return;
                }

                _guardHoldUntil.TryRemove(agentId, out _);
            }

            // The kill switch comes before the guard, so a stopped agent adds nothing to its guard counters.
            if (_wakeGate?.Check(agentId) is { Allowed: false } denied)
            {
                LogKillSwitchSkipped(_logger, agentId, denied.Reason);
                Interlocked.Increment(ref tally.SkippedByKillSwitch);
                return;
            }

            // Then the modules' own gates (for example the Constitution acknowledgement, doc 24). One that throws denies: fail closed.
            foreach (var gate in _asyncGates)
            {
                WakeGateDecision gated;
                try
                {
                    gated = await gate.CheckAsync(agentId, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogGateFailed(_logger, ex, gate.GetType().Name, agentId);
                    gated = WakeGateDecision.Deny("A wake gate failed, so the wake is denied.");
                }

                if (!gated.Allowed)
                {
                    LogGateSkipped(_logger, agentId, gate.GetType().Name, gated.Reason);
                    Interlocked.Increment(ref tally.SkippedByAsyncGate);
                    return;
                }
            }

            // Then the work-life simulation: a Resting agent keeps its inbox and adds nothing to the guard counters either.
            if (_availability is not null
                && await _availability.GetAsync(agentId, ct).ConfigureAwait(false) is { CanWake: false } resting)
            {
                LogRestingSkipped(_logger, agentId, resting.Reason, resting.ResumesAt);
                Interlocked.Increment(ref tally.SkippedByAvailability);
                return;
            }

            var verdict = _guard.Check(new AgentWake(agentId.ToString("D"), WakeKind.Standard));
            if (verdict.Tripped)
            {
                if (_options.GuardTripBackoff > TimeSpan.Zero)
                    _guardHoldUntil[agentId] = now + _options.GuardTripBackoff;
                LogGuardSkipped(_logger, agentId, verdict.Kind);
                await RecordTripAsync(agentId, verdict, ct).ConfigureAwait(false);
                Interlocked.Increment(ref tally.SkippedByGuard);
                return;
            }

            var sessionId = Guid.CreateVersion7();
            var request = new TurnStartRequest(
                agentId,
                sessionId,
                TurnRole.Actor,
                // One holder per turn, not per agent: a turn that outlives its lease must not release or complete what the next turn of the same agent holds.
                $"{_options.HolderPrefix}:{agentId:D}:{sessionId:N}",
                // Blank route: the gateway resolves this agent's own policy default route (doc 05, per-agent routing).
                // The agent's own grants (doc 06, "Created"): a tool outside them is never offered. No grant, no tool.
                string.Empty,
                await _grants.GrantedToolsAsync(agentId, ct).ConfigureAwait(false),
                _options.MaxItemsPerTurn);
            TurnStartResult result;
            var slots = Slots();
            await slots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                result = await _turns.StartAsync(request, ct).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }

            if (!result.Started)
            {
                Interlocked.Increment(ref tally.SkippedNothingDue);
            }
            else if (result.Outcome is { Reason: TurnEndReason.LeaseLost })
            {
                LogLeaseNotAcquired(_logger, agentId);
                Interlocked.Increment(ref tally.SkippedLeaseNotAcquired);
            }
            else
            {
                Interlocked.Increment(ref tally.TurnsStarted);
                NoteTurnEnd(agentId, result.Outcome?.Reason, now);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogWakeFailed(_logger, ex, agentId);
            Interlocked.Increment(ref tally.Errors);
            // A start that throws leaves the item pending, so without a hold the next pass (2 s later) fails and counts a wake again until the
            // wakes-per-hour guard trips and admits a healthy agent to the Psych Ward (soak v3). Back off like a failed gateway call.
            BackOff(agentId, _time.GetUtcNow());
        }
        finally
        {
            _inFlight.TryRemove(agentId, out _);
        }
    }

    /// <summary>
    /// Backs the agent off after a gateway failure: the wait doubles with each failure in a row, up to the maximum, with jitter. A turn
    /// that ends any other way clears the count. The hold is the same one a loop guard trip uses, so a held agent costs no turn.
    /// </summary>
    private void NoteTurnEnd(Guid agentId, TurnEndReason? reason, DateTimeOffset now)
    {
        if (reason is not (TurnEndReason.GatewayFailed or TurnEndReason.ContextOverflow))
        {
            _gatewayFailuresInARow.TryRemove(agentId, out _);
            return;
        }

        BackOff(agentId, now);
    }

    private void BackOff(Guid agentId, DateTimeOffset now)
    {
        if (_options.FailedTurnBackoff <= TimeSpan.Zero)
            return;

        var failures = _gatewayFailuresInARow.AddOrUpdate(agentId, 1, static (_, n) => n < 30 ? n + 1 : n);
        var seconds = Math.Min(_options.FailedTurnBackoffMax.TotalSeconds, _options.FailedTurnBackoff.TotalSeconds * Math.Pow(2, failures - 1));
        if (_options.FailedTurnBackoffJitter > 0)
            seconds *= 1 + _options.FailedTurnBackoffJitter * ((Random.Shared.NextDouble() * 2) - 1);
        seconds = Math.Min(seconds, _options.FailedTurnBackoffMax.TotalSeconds);
        var until = now + TimeSpan.FromSeconds(seconds);
        _guardHoldUntil.AddOrUpdate(agentId, until, (_, existing) => existing > until ? existing : until);
        LogFailedTurnBackoff(_logger, agentId, failures, TimeSpan.FromSeconds(seconds));
    }

    /// <summary>Counts for one pass. Each agent's task updates these with interlocked increments.</summary>
    private sealed class Tally
    {
        public int TurnsStarted;
        public int SkippedByGuard;
        public int SkippedByKillSwitch;
        public int SkippedByAvailability;
        public int SkippedByAsyncGate;
        public int SkippedLeaseNotAcquired;
        public int SkippedNothingDue;
        public int Errors;

        public AgentSchedulerPass ToPass(int agentsDue) => new(
            agentsDue,
            Volatile.Read(ref TurnsStarted),
            Volatile.Read(ref SkippedByGuard),
            Volatile.Read(ref SkippedLeaseNotAcquired),
            Volatile.Read(ref SkippedNothingDue),
            Volatile.Read(ref Errors),
            Volatile.Read(ref SkippedByKillSwitch),
            Volatile.Read(ref SkippedByAvailability),
            Volatile.Read(ref SkippedByAsyncGate));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Agent {AgentId} was not woken: wake gate {Gate} denied it ({Reason}). Its inbox items stay pending.")]
    private static partial void LogGateSkipped(ILogger logger, Guid agentId, string gate, string? reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Wake gate {Gate} failed for agent {AgentId}; the wake is denied.")]
    private static partial void LogGateFailed(ILogger logger, Exception exception, string gate, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent {AgentId}: {Failures} gateway failure(s) in a row; its next wake waits {Delay}.")]
    private static partial void LogFailedTurnBackoff(ILogger logger, Guid agentId, int failures, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent {AgentId} was not woken: loop guard {GuardKind} tripped. Its inbox items stay pending.")]
    private static partial void LogGuardSkipped(ILogger logger, Guid agentId, GuardKind? guardKind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Agent {AgentId} was not woken: the kill switch denies it ({Reason}). Its inbox items stay pending.")]
    private static partial void LogKillSwitchSkipped(ILogger logger, Guid agentId, string? reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Agent {AgentId} was not woken: it is Resting ({Reason}), resumes at {ResumesAt}. Its inbox items stay pending.")]
    private static partial void LogRestingSkipped(ILogger logger, Guid agentId, string? reason, DateTimeOffset? resumesAt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Agent {AgentId} was not woken: its lease is held by another turn.")]
    private static partial void LogLeaseNotAcquired(ILogger logger, Guid agentId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Starting a turn for agent {AgentId} failed. The pass continues with the other agents.")]
    private static partial void LogWakeFailed(ILogger logger, Exception exception, Guid agentId);
}

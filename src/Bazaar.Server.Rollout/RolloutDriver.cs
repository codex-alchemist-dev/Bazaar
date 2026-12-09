using System.Text.Json;
using Bazaar.Release.Sbom;
using Bazaar.Server.Modules.Releases;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Kodo.Rings;
using Microsoft.Extensions.Logging;
using KodoRing = Cdax.Kodo.Rings.ReleaseRing;
using ReleaseChannel = Bazaar.Server.Modules.Releases.ReleaseChannel;
using ReleaseRing = Bazaar.Server.Modules.Releases.ReleaseRing;

namespace Bazaar.Server.Rollout;

/// <summary>The result of one evaluation of one build.</summary>
/// <param name="Outcome">One of <see cref="RolloutOutcomes"/>.</param>
/// <param name="Record">The record after the evaluation, or null when none was read.</param>
public sealed record RolloutEvaluation(string Outcome, RolloutRecord? Record);

/// <summary>Fixed outcome words of <see cref="RolloutEvaluation"/>.</summary>
public static class RolloutOutcomes
{
    /// <summary>Not rolling (nothing to evaluate), or an unalerted halt that was re-sent.</summary>
    public const string Idle = "idle";

    /// <summary>No collector data: the ring holds and never clears.</summary>
    public const string HeldNoSignal = "held_no_signal";

    /// <summary>The data was too thin to say. The ring holds.</summary>
    public const string HeldInsufficient = "held_insufficient";

    /// <summary>Healthy, but the probation is not over.</summary>
    public const string HeldProbation = "held_probation";

    /// <summary>The release's SBOM shows a blocking vulnerability or licence, has no SBOM, or could not be scanned (doc 49 section 3). The ring holds.</summary>
    public const string HeldSecurity = "held_security";

    /// <summary>The ring cleared and the next one started.</summary>
    public const string Advanced = "advanced";

    /// <summary>The broad ring cleared. The build is complete.</summary>
    public const string Completed = "completed";

    /// <summary>A rule tripped. The build is halted.</summary>
    public const string Halted = "halted";

    /// <summary>Another writer changed the record first. Nothing was written. The next tick retries.</summary>
    public const string Conflict = "conflict";

    /// <summary>The record or its stored state could not be read. Nothing moves.</summary>
    public const string Corrupt = "corrupt";

    /// <summary>The store could not be reached. Nothing moves.</summary>
    public const string StoreUnavailable = "store_unavailable";
}

/// <summary>
/// The staged-ring rollout driver (doc 49 sections 6 and 7; doc 46 sections 16.6 and 16.11). It keeps the persisted release record,
/// evaluates each rolling build's live ring against its cohort signals on a schedule, clears the ring and starts the next one only
/// when Kodo's rules say healthy and the probation is over, halts the moment a rule trips, and resumes a halted build only after the
/// owner's step-up approval. The pure rules stay where they are: <see cref="ReleaseCandidateLifecycle"/> for the build's status,
/// <see cref="ReleaseRingMonitor"/> and <see cref="RingRollouts"/> for the rings.
/// </summary>
/// <remarks>
/// Failure rules. No collector data holds the ring, never clears it (doc 46 16.6: no halt or clearance by silence). A halt is saved first,
/// then audited and alerted; a failed alert is retried every tick until it is delivered. A halt never touches an installed build.
/// Rollback (owner decision 2026-12-09): a halt in the canary or early ring asks <see cref="IRolloutRollbackRequester"/> to roll back the
/// installs in those rings (setting <c>AutoRollbackRings</c>); a halt in broad never does, and the alert carries the manual-rollback offer.
/// A request that is not accepted is retried every tick. With no requester composed the audit log says so and the owner rolls back by hand.
/// </remarks>
public sealed class RolloutDriver : IRolloutService
{
    private const string _actor = "rollout";

    private readonly IRolloutStore _store;
    private readonly ICohortSignalSource? _signals;
    private readonly IRolloutAlertSink? _alerts;
    private readonly IAuditLog? _audit;
    private readonly IRingResumeGate? _resumeGate;
    private readonly IRolloutRollbackRequester? _rollback;
    private readonly IReleasePromotionGate? _promotionGate;
    private readonly RolloutOptions _options;
    private readonly TimeProvider _time;
    private readonly ReleaseCandidateLifecycle _lifecycle;
    private readonly ReleaseRingMonitor _monitor;
    private readonly ILogger<RolloutDriver> _log;

    /// <summary>Creates the driver. The signal source, alert sink, audit log and resume gate are optional: without a signal source nothing clears, without a resume gate nothing resumes.</summary>
    public RolloutDriver(
        IRolloutStore store,
        RolloutOptions options,
        TimeProvider time,
        ILogger<RolloutDriver> log,
        ICohortSignalSource? signals = null,
        IRolloutAlertSink? alerts = null,
        IAuditLog? audit = null,
        IRingResumeGate? resumeGate = null,
        IReleasePromotionGate? promotionGate = null,
        IRolloutRollbackRequester? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(log);
        options.Validate();
        _store = store;
        _options = options;
        _time = time;
        _log = log;
        _signals = signals;
        _alerts = alerts;
        _audit = audit;
        _resumeGate = resumeGate;
        _rollback = rollback;
        _promotionGate = promotionGate;
        _lifecycle = new ReleaseCandidateLifecycle(time);
        _monitor = new ReleaseRingMonitor(options.Profiles, time);
    }

    /// <inheritdoc />
    public async ValueTask<RolloutResult> ProposeAsync(string version, string channel, string actor, CancellationToken cancellationToken)
    {
        if (!RolloutMapping.TryChannel(channel, out ReleaseChannel releaseChannel) || RolloutIds.ReleaseId(channel, version) is not { } releaseId
            || string.IsNullOrWhiteSpace(actor))
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }

        try
        {
            IReadOnlyList<RolloutRecord> sameVersion = await _store.ListByVersionAsync(version, cancellationToken).ConfigureAwait(false);
            ReleaseCandidate candidate;
            try
            {
                candidate = _lifecycle.Propose(version, releaseChannel, sameVersion.Select(RolloutMapping.ToCandidate).OfType<ReleaseCandidate>());
            }
            catch (InvalidOperationException)
            {
                return new RolloutResult(null, RolloutRefusals.VersionHalted);
            }

            RolloutRecord record = new(
                releaseId, version, channel, RolloutMapping.Word(candidate.Ring), RolloutStatuses.Candidate, candidate.StatusChangedAt, null,
                RolloutMapping.ToJson(ReleaseRollout.Begin(releaseId, RolloutMapping.ToKodo(releaseChannel))), null, false, 1);
            if (!await _store.TryInsertAsync(record, cancellationToken).ConfigureAwait(false))
            {
                return new RolloutResult(await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false), RolloutRefusals.AlreadyExists);
            }

            await AuditAsync("rollout.proposed", actor, releaseId, record.Ring, null, cancellationToken).ConfigureAwait(false);
            return new RolloutResult(record, null);
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "proposing", releaseId);
            return new RolloutResult(null, RolloutRefusals.StoreUnavailable);
        }
    }

    /// <inheritdoc />
    public async ValueTask<RolloutResult> StartAsync(string releaseId, string actor, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor))
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }

        try
        {
            RolloutRecord? record = await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return new RolloutResult(null, RolloutRefusals.NotFound);
            }

            if (Load(record) is not { } state)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState);
            }

            if (state.Candidate.Status != ReleaseCandidateStatus.Candidate)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState);
            }

            ReleaseCandidate started = _lifecycle.Start(state.Candidate);
            RingTransition transition = RingRollouts.Start(state.Rollout, RolloutMapping.ToKodo(started.Ring), _options.Profiles[state.Rollout.Channel], _time.GetUtcNow());
            if (!transition.Applied)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState, transition.Refusal);
            }

            RolloutRecord next = RolloutMapping.WithCandidate(record, started) with { RolloutJson = RolloutMapping.ToJson(transition.Rollout) };
            if (!await _store.TryReplaceAsync(next, record.Revision, cancellationToken).ConfigureAwait(false))
            {
                return new RolloutResult(record, RolloutRefusals.Conflict);
            }

            await AuditAsync("rollout.started", actor, releaseId, next.Ring, null, cancellationToken).ConfigureAwait(false);
            return new RolloutResult(next with { Revision = record.Revision + 1 }, null);
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "starting", releaseId);
            return new RolloutResult(null, RolloutRefusals.StoreUnavailable);
        }
    }

    /// <inheritdoc />
    public async ValueTask<RolloutResult> HaltAsync(string releaseId, string actor, string reasonCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor) || !IsCode(reasonCode))
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }

        try
        {
            RolloutRecord? record = await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return new RolloutResult(null, RolloutRefusals.NotFound);
            }

            if (Load(record) is not { } state || state.Candidate.Status != ReleaseCandidateStatus.Rolling || RolloutMapping.LiveRing(state.Rollout) is not { } live)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState);
            }

            // A manual halt is recorded as a decision with one rule and a zero cohort, so a resume has a digest to bind its approval to.
            DateTimeOffset now = _time.GetUtcNow();
            CohortSignals zero = new(releaseId, live.Ring, now, now, 0, 0, 0, 0, 0, 0, [], 0m, 0, 0, []);
            RingEvaluation evaluation = new(RingVerdict.Halt, [new HaltReason(reasonCode, 0m, 0m, 0, 0)], [], []);
            RingHaltDecision decision = RingHaltDecision.Create(evaluation, zero, state.Rollout.Channel, now);
            RingTransition halted = RingRollouts.Halt(state.Rollout, decision);
            if (!halted.Applied)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState, halted.Refusal);
            }

            return await SaveHaltAsync(record, state.Candidate, halted.Rollout, decision, actor, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "halting", releaseId);
            return new RolloutResult(null, RolloutRefusals.StoreUnavailable);
        }
    }

    /// <inheritdoc />
    public async ValueTask<RolloutResult> ResumeAsync(
        string releaseId, string actor, IReadOnlySet<string> grantedControls, string reasonCode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(grantedControls);
        Principal requester;
        try
        {
            requester = Principal.User(actor);
        }
        catch (ArgumentException)
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }
        catch (FormatException)
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }

        if (!IsCode(reasonCode))
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }

        try
        {
            RolloutRecord? record = await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return new RolloutResult(null, RolloutRefusals.NotFound);
            }

            if (Load(record) is not { } state || state.Candidate.Status != ReleaseCandidateStatus.Halted)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState);
            }

            RingProgress? haltedRing = RolloutMapping.HaltedRing(state.Rollout);
            RingHaltDecision? decision = RolloutMapping.ParseDecision(record.HaltDecisionJson);
            if (haltedRing is null || decision is null || decision.Digest != haltedRing.HaltDigest)
            {
                return new RolloutResult(record, RolloutRefusals.NotResumable);
            }

            if (_resumeGate is null)
            {
                return new RolloutResult(record, RolloutRefusals.ApprovalRequired, "approval_unavailable");
            }

            RingResumeResult answer = await _resumeGate.RequestResumeAsync(new RingResumeRequest(decision, requester, grantedControls), cancellationToken).ConfigureAwait(false);
            if (!answer.Resumed)
            {
                return new RolloutResult(record, RolloutRefusals.ApprovalRequired, answer.Refusal);
            }

            RingTransition resumed = RingRollouts.Resume(state.Rollout, haltedRing.Ring, answer, _time.GetUtcNow());
            if (!resumed.Applied)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState, resumed.Refusal);
            }

            ReleaseCandidate candidate = _lifecycle.Resume(state.Candidate, hadStarted: true);
            RolloutRecord next = RolloutMapping.WithCandidate(record, candidate) with { RolloutJson = RolloutMapping.ToJson(resumed.Rollout), HaltAlerted = true, RollbackPending = false };
            if (!await _store.TryReplaceAsync(next, record.Revision, cancellationToken).ConfigureAwait(false))
            {
                return new RolloutResult(record, RolloutRefusals.Conflict);
            }

            // The audit entry carries what the approver was shown (the decision digest) and the approval id, so a resume is audited with the signals.
            await AuditAsync("rollout.resumed", actor, releaseId, next.Ring, new { reason = reasonCode, approvalId = answer.ApprovalId, decisionDigest = answer.DecisionDigest, rules = decision.Reasons.Select(r => r.RuleId) }, cancellationToken).ConfigureAwait(false);
            await TrySendAsync(new RolloutAlert(RolloutAlertKinds.Resumed, releaseId, next.Ring, [reasonCode], answer.DecisionDigest, false), cancellationToken).ConfigureAwait(false);
            return new RolloutResult(next with { Revision = record.Revision + 1 }, null);
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "resuming", releaseId);
            return new RolloutResult(null, RolloutRefusals.StoreUnavailable);
        }
    }

    /// <inheritdoc />
    public async ValueTask<RolloutRecord?> GetAsync(string releaseId, CancellationToken cancellationToken) =>
        await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RolloutRecord>> ListRecentAsync(int limit, CancellationToken cancellationToken) =>
        await _store.ListRecentAsync(Math.Clamp(limit, 1, 500), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The owner's override for a ring that holds on insufficient data (doc 46 section 16.6: "the ring stays where it is until the owner
    /// acts"), for example the first build on a channel, which has no baseline. It supplies a healthy verdict for the live ring and nothing
    /// else: the probation must still be over, a halted build cannot advance, and the next tick evaluates the new ring as usual. Audited.
    /// The caller checks that the actor is the owner or holds a delegated release authority (doc 49 section 7).
    /// </summary>
    /// <inheritdoc />
    public async ValueTask<RolloutResult> AdvanceAsync(string releaseId, string actor, string reasonCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(actor) || !IsCode(reasonCode))
        {
            return new RolloutResult(null, RolloutRefusals.InvalidInput);
        }

        try
        {
            RolloutRecord? record = await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return new RolloutResult(null, RolloutRefusals.NotFound);
            }

            if (Load(record) is not { } state || state.Candidate.Status != ReleaseCandidateStatus.Rolling || RolloutMapping.LiveRing(state.Rollout) is not { } live)
            {
                return new RolloutResult(record, RolloutRefusals.WrongState);
            }

            RolloutEvaluation result = await ClearAndAdvanceAsync(record, state, live, RingVerdict.Healthy, gateSkipped: false, actor, cancellationToken, reasonCode).ConfigureAwait(false);
            return result.Outcome switch
            {
                RolloutOutcomes.Advanced or RolloutOutcomes.Completed => new RolloutResult(result.Record, null),
                RolloutOutcomes.Conflict => new RolloutResult(record, RolloutRefusals.Conflict),
                RolloutOutcomes.HeldProbation => new RolloutResult(record, RolloutRefusals.WrongState, "probation_not_over"),
                RolloutOutcomes.HeldSecurity => new RolloutResult(record, RolloutRefusals.WrongState, "sbom_gate_holds"),
                _ => new RolloutResult(record, RolloutRefusals.WrongState, result.Outcome),
            };
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "advancing", releaseId);
            return new RolloutResult(null, RolloutRefusals.StoreUnavailable);
        }
    }

    /// <summary>
    /// Evaluates every build that needs attention: rolling builds get their live ring checked, and halted builds whose alert is not yet
    /// delivered get it again. One build's failure never stops the others. Returns the outcomes for logging and tests.
    /// </summary>
    public async ValueTask<IReadOnlyList<RolloutEvaluation>> EvaluateAllAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<RolloutRecord> records;
        try
        {
            records = await _store.ListNeedingAttentionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            RolloutLog.TickStoreUnavailable(_log, ex);
            return [new RolloutEvaluation(RolloutOutcomes.StoreUnavailable, null)];
        }

        List<RolloutEvaluation> results = [];
        foreach (RolloutRecord record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                results.Add(await EvaluateAsync(record.ReleaseId, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                RolloutLog.EvaluateFailed(_log, ex, record.ReleaseId);
                results.Add(new RolloutEvaluation(RolloutOutcomes.Corrupt, record));
            }
        }

        return results;
    }

    /// <summary>Evaluates one build now.</summary>
    public async ValueTask<RolloutEvaluation> EvaluateAsync(string releaseId, CancellationToken cancellationToken)
    {
        RolloutRecord? record;
        try
        {
            record = await _store.GetAsync(releaseId, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "evaluating", releaseId);
            return new RolloutEvaluation(RolloutOutcomes.StoreUnavailable, null);
        }

        if (record is null)
        {
            return new RolloutEvaluation(RolloutOutcomes.Idle, null);
        }

        if (Load(record) is not { } state)
        {
            RolloutLog.RecordUnreadable(_log, releaseId);
            return new RolloutEvaluation(RolloutOutcomes.Corrupt, record);
        }

        try
        {
            if (state.Candidate.Status == ReleaseCandidateStatus.Halted)
            {
                return new RolloutEvaluation(RolloutOutcomes.Idle, await RetryHaltWorkAsync(record, cancellationToken).ConfigureAwait(false));
            }

            if (state.Candidate.Status != ReleaseCandidateStatus.Rolling || RolloutMapping.LiveRing(state.Rollout) is not { } live)
            {
                return new RolloutEvaluation(RolloutOutcomes.Idle, record);
            }

            return await EvaluateRingAsync(record, state, live, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            RolloutLog.StoreUnavailable(_log, ex, "evaluating", releaseId);
            return new RolloutEvaluation(RolloutOutcomes.StoreUnavailable, record);
        }
    }

    private async ValueTask<RolloutEvaluation> EvaluateRingAsync(RolloutRecord record, State state, RingProgress live, CancellationToken cancellationToken)
    {
        ReleaseRing ring = RolloutMapping.FromKodo(live.Ring);
        ReleaseChannel channel = state.Candidate.Channel;
        RingChannelProfile profile = _options.Profiles[state.Rollout.Channel];
        DateTimeOffset now = _time.GetUtcNow();
        RingVerdict verdict;
        bool gateSkipped = false;

        if (!_options.IsGateEnabled(channel, ring))
        {
            // An operator switched this gate off (never stable:broad). The ring still has to stay live for its probation.
            verdict = RingVerdict.Healthy;
            gateSkipped = true;
        }
        else
        {
            (CohortSignals? cohort, CohortSignals? baseline) = await CollectAsync(record, state, live, profile, now, cancellationToken).ConfigureAwait(false);
            if (cohort is null)
            {
                return new RolloutEvaluation(RolloutOutcomes.HeldNoSignal, record);
            }

            RingCheck check = _monitor.Check(state.Rollout, live.Ring, cohort, baseline);
            if (check.Decision is { } decision)
            {
                return new RolloutEvaluation(RolloutOutcomes.Halted, (await SaveHaltAsync(record, state.Candidate, check.Rollout, decision, _actor, cancellationToken).ConfigureAwait(false)).Record ?? record);
            }

            verdict = check.Evaluation.Verdict;
            if (verdict == RingVerdict.InsufficientData)
            {
                return new RolloutEvaluation(RolloutOutcomes.HeldInsufficient, record);
            }
        }

        return await ClearAndAdvanceAsync(record, state, live, verdict, gateSkipped, _actor, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Clears the live ring (its probation must be over) and starts the next ring, or completes the build after broad. Shared by the gate and
    /// by the owner's <see cref="AdvanceAsync"/> for a ring stuck on insufficient data.
    /// </summary>
    private async ValueTask<RolloutEvaluation> ClearAndAdvanceAsync(
        RolloutRecord record, State state, RingProgress live, RingVerdict verdict, bool gateSkipped, string actor, CancellationToken cancellationToken, string? reasonCode = null)
    {
        ReleaseRing ring = RolloutMapping.FromKodo(live.Ring);
        RingChannelProfile profile = _options.Profiles[state.Rollout.Channel];
        DateTimeOffset now = _time.GetUtcNow();
        if (_promotionGate is not null)
        {
            // A build leaves its ring only when its SBOM scan is clean (doc 49 section 3). Not even the owner's advance skips a known critical.
            PromotionVerdict verdict2 = await _promotionGate.CheckAsync(record.Version, RolloutMapping.Word(ring), cancellationToken).ConfigureAwait(false);
            if (!verdict2.Allowed)
            {
                RolloutLog.PromotionHeld(_log, record.ReleaseId, verdict2.Reason);
                return new RolloutEvaluation(RolloutOutcomes.HeldSecurity, record);
            }
        }

        RingTransition cleared = RingRollouts.Clear(state.Rollout, live.Ring, verdict, profile, now);
        if (!cleared.Applied)
        {
            return new RolloutEvaluation(RolloutOutcomes.HeldProbation, record);
        }

        ReleaseRollout rollout = cleared.Rollout;
        ReleaseCandidate candidate = _lifecycle.ApplyGate(state.Candidate, GateDecision.Continue);
        string outcome = RolloutOutcomes.Completed;
        if (ReleaseRings.Next(ring) is { } nextRing)
        {
            RingTransition started = RingRollouts.Start(rollout, RolloutMapping.ToKodo(nextRing), profile, now);
            if (!started.Applied)
            {
                RolloutLog.NextRingWillNotStart(_log, ring.ToString(), record.ReleaseId, nextRing.ToString(), started.Refusal);
                return new RolloutEvaluation(RolloutOutcomes.Corrupt, record);
            }

            rollout = started.Rollout;
            outcome = RolloutOutcomes.Advanced;
        }

        RolloutRecord next = RolloutMapping.WithCandidate(record, candidate) with { RolloutJson = RolloutMapping.ToJson(rollout) };
        if (!await _store.TryReplaceAsync(next, record.Revision, cancellationToken).ConfigureAwait(false))
        {
            return new RolloutEvaluation(RolloutOutcomes.Conflict, record);
        }

        await AuditAsync(
            outcome == RolloutOutcomes.Advanced ? "rollout.ring_advanced" : "rollout.completed",
            actor,
            record.ReleaseId,
            next.Ring,
            new { from = RolloutMapping.Word(ring), verdict = verdict.ToString(), gateSkipped, byOwner = actor != _actor, reason = reasonCode },
            cancellationToken).ConfigureAwait(false);
        return new RolloutEvaluation(outcome, next with { Revision = record.Revision + 1 });
    }

    private async ValueTask<(CohortSignals? Cohort, CohortSignals? Baseline)> CollectAsync(
        RolloutRecord record, State state, RingProgress live, RingChannelProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_signals is null)
        {
            RolloutLog.NoSignalSource(_log, record.ReleaseId, live.Ring.ToString());
            return (null, null);
        }

        DateTimeOffset windowStart = now - profile.Halt.ObservationWindow;
        string ringWord = RolloutMapping.Word(RolloutMapping.FromKodo(live.Ring));
        try
        {
            RolloutCohortReport? report = await _signals.GetCohortAsync(record.Version, record.Channel, ringWord, windowStart, now, cancellationToken).ConfigureAwait(false);
            if (report is null)
            {
                return (null, null);
            }

            CohortSignals cohort = RolloutMapping.ToCohort(report, record.ReleaseId, live.Ring);
            CohortSignals? baseline = null;
            RolloutRecord? previous = await _store.GetLatestCompleteAsync(record.Channel, record.ReleaseId, cancellationToken).ConfigureAwait(false);
            if (previous is not null)
            {
                RolloutCohortReport? baselineReport = await _signals.GetBaselineAsync(previous.Version, record.Channel, ringWord, windowStart, now, cancellationToken).ConfigureAwait(false);
                baseline = baselineReport is null ? null : RolloutMapping.ToCohort(baselineReport, previous.ReleaseId, live.Ring);
            }

            return (cohort, baseline);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not IOException)
        {
            RolloutLog.SignalSourceFailed(_log, ex, record.ReleaseId);
            return (null, null);
        }
    }

    private async ValueTask<RolloutResult> SaveHaltAsync(
        RolloutRecord record, ReleaseCandidate candidate, ReleaseRollout haltedRollout, RingHaltDecision decision, string actor, CancellationToken cancellationToken)
    {
        string reason = "halted:" + string.Join(',', decision.Reasons.Select(r => r.RuleId));
        ReleaseCandidate halted = _lifecycle.Halt(candidate, reason.Length <= 200 ? reason : reason[..200]);
        RolloutRecord next = RolloutMapping.WithCandidate(record, halted) with
        {
            RolloutJson = RolloutMapping.ToJson(haltedRollout),
            HaltDecisionJson = RolloutMapping.ToJson(decision),
            HaltAlerted = false,
            RollbackPending = false,
        };
        bool wantsRollback = RolloutMapping.TryRing(next.Ring, out ReleaseRing haltedRing) && _options.AutoRollsBack(haltedRing);
        next = next with { RollbackPending = wantsRollback && _rollback is not null };
        if (!await _store.TryReplaceAsync(next, record.Revision, cancellationToken).ConfigureAwait(false))
        {
            return new RolloutResult(record, RolloutRefusals.Conflict);
        }

        next = next with { Revision = record.Revision + 1 };
        await AuditAsync(
            "rollout.halted",
            actor,
            record.ReleaseId,
            next.Ring,
            new { decisionId = decision.DecisionId, decisionDigest = decision.Digest, rules = decision.Reasons.Select(r => r.RuleId), modules = decision.Modules, probes = decision.Probes },
            cancellationToken).ConfigureAwait(false);
        if (wantsRollback && _rollback is null)
        {
            await AuditAsync("rollout.rollback_unavailable", actor, record.ReleaseId, next.Ring, new { decisionDigest = decision.Digest }, cancellationToken).ConfigureAwait(false);
        }

        next = await SendHaltAlertAsync(next, decision, cancellationToken).ConfigureAwait(false);
        return new RolloutResult(await RequestRollbackAsync(next, decision, cancellationToken).ConfigureAwait(false), null);
    }

    private async ValueTask<RolloutRecord> RetryHaltWorkAsync(RolloutRecord record, CancellationToken cancellationToken)
    {
        if (RolloutMapping.ParseDecision(record.HaltDecisionJson) is not { } decision)
        {
            return record;
        }

        if (!record.HaltAlerted)
        {
            record = await SendHaltAlertAsync(record, decision, cancellationToken).ConfigureAwait(false);
        }

        return await RequestRollbackAsync(record, decision, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks for the automatic rollback of a halt in the canary or early ring. The rings named are every ring up to the halted one that auto-rolls
    /// back, so a halt in early also names canary. Broad is never named. A refused or failed request leaves the record pending for the next tick.
    /// </summary>
    private async ValueTask<RolloutRecord> RequestRollbackAsync(RolloutRecord record, RingHaltDecision decision, CancellationToken cancellationToken)
    {
        if (!record.RollbackPending || _rollback is null || !RolloutMapping.TryRing(record.Ring, out ReleaseRing haltedRing))
        {
            return record;
        }

        string[] rings = [.. Enum.GetValues<ReleaseRing>().Where(r => r <= haltedRing && _options.AutoRollsBack(r)).Select(RolloutMapping.Word)];
        RolloutRollbackOutcome outcome;
        try
        {
            outcome = rings.Length == 0
                ? RolloutRollbackOutcome.Accepted
                : await _rollback.RequestRollbackAsync(new RolloutRollbackRequest(record.ReleaseId, record.Version, record.Channel, rings, decision.Digest), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RolloutLog.RollbackFailed(_log, ex, record.ReleaseId);
            return record;
        }

        if (outcome == RolloutRollbackOutcome.Waiting)
        {
            return record;
        }

        RolloutRecord done = record with { RollbackPending = false };
        if (!await _store.TryReplaceAsync(done, record.Revision, cancellationToken).ConfigureAwait(false))
        {
            return record;
        }

        if (outcome == RolloutRollbackOutcome.Declined)
        {
            await AuditAsync("rollout.rollback_declined", _actor, record.ReleaseId, record.Ring, new { rings, decisionDigest = decision.Digest }, cancellationToken).ConfigureAwait(false);
            return done with { Revision = record.Revision + 1 };
        }

        await AuditAsync("rollout.rollback_requested", _actor, record.ReleaseId, record.Ring, new { rings, decisionDigest = decision.Digest }, cancellationToken).ConfigureAwait(false);
        return done with { Revision = record.Revision + 1 };
    }

    private async ValueTask<RolloutRecord> SendHaltAlertAsync(RolloutRecord record, RingHaltDecision decision, CancellationToken cancellationToken)
    {
        bool broad = record.Ring == RolloutMapping.Word(ReleaseRing.Broad);
        RolloutAlert alert = new(RolloutAlertKinds.Halted, record.ReleaseId, record.Ring, [.. decision.Reasons.Select(r => r.RuleId)], decision.Digest, broad);
        if (!await TrySendAsync(alert, cancellationToken).ConfigureAwait(false))
        {
            return record;
        }

        RolloutRecord alerted = record with { HaltAlerted = true };
        return await _store.TryReplaceAsync(alerted, record.Revision, cancellationToken).ConfigureAwait(false) ? alerted with { Revision = record.Revision + 1 } : record;
    }

    private async ValueTask<bool> TrySendAsync(RolloutAlert alert, CancellationToken cancellationToken)
    {
        if (_alerts is null)
        {
            RolloutLog.NoAlertSink(_log, alert.Kind, alert.ReleaseId);
            return false;
        }

        try
        {
            await _alerts.SendAsync(alert, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RolloutLog.AlertFailed(_log, ex, alert.Kind, alert.ReleaseId);
            return false;
        }
    }

    private async ValueTask AuditAsync(string kind, string actor, string releaseId, string ring, object? detail, CancellationToken cancellationToken)
    {
        if (_audit is null)
        {
            RolloutLog.NoAuditLog(_log, kind, releaseId);
            return;
        }

        try
        {
            string payload = JsonSerializer.Serialize(new { releaseId, ring, detail }, RolloutMapping.Json);
            await _audit.AppendAsync(new AuditEntry(_time.GetUtcNow(), actor, kind, payload), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RolloutLog.AuditFailed(_log, ex, kind, releaseId);
        }
    }

    private static bool IsCode(string? value) =>
        value is { Length: > 0 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    private static State? Load(RolloutRecord record) =>
        RolloutMapping.ToCandidate(record) is { } candidate && RolloutMapping.ParseRollout(record.RolloutJson) is { } rollout ? new State(candidate, rollout) : null;

    private sealed record State(ReleaseCandidate Candidate, ReleaseRollout Rollout);
}

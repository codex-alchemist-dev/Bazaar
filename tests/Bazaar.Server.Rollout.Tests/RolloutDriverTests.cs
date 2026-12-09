using Bazaar.Release.Sbom;
using Bazaar.Server.Rollout;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Rollout.Tests;

public class RolloutDriverTests
{
    private const string _version = "0.2.0+abc1234";
    private const string _id = "stable:0.2.0_abc1234";
    private static readonly HashSet<string> _approver = new(["kodo.runbook.approve"], StringComparer.Ordinal);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeStore _store = new();
    private readonly FakeSignals _signals = new();
    private readonly FakeAlerts _alerts = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeResumeGate _gate = new();
    private readonly FakeRollback _rollback = new();

    private sealed class FakePromotionGate(PromotionVerdict verdict) : IReleasePromotionGate
    {
        public List<string> Rings { get; } = [];

        public ValueTask<PromotionVerdict> CheckAsync(string version, string ring, CancellationToken cancellationToken = default)
        {
            Rings.Add(ring);
            return ValueTask.FromResult(verdict);
        }
    }

    private RolloutDriver Driver(RolloutOptions? options = null, bool signals = true, bool gate = true, IReleasePromotionGate? promotion = null, bool rollback = true) =>
        new(_store, options ?? new RolloutOptions(), _time, NullLogger<RolloutDriver>.Instance, signals ? _signals : null, _alerts, _audit, gate ? _gate : null, promotion, rollback ? _rollback : null);

    [Fact]
    public async Task A_critical_vulnerability_in_the_sbom_holds_the_build_in_canary_even_when_healthy_and_for_the_owner_too()
    {
        PreviousBuild();
        HealthyEverywhere();
        var block = new FakePromotionGate(new PromotionVerdict(false, "critical_vulnerability", ["CVE-1"]));
        RolloutDriver driver = Driver(promotion: block);
        Assert.True((await driver.ProposeAsync(_version, "stable", "owner", Ct)).Applied);
        Assert.True((await driver.StartAsync(_id, "owner", Ct)).Applied);
        _time.Advance(TimeSpan.FromHours(25));

        Assert.Equal(RolloutOutcomes.HeldSecurity, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        RolloutResult owner = await driver.AdvanceAsync(_id, "owner", "override_try", Ct);

        Assert.Equal("canary", _store.Row(_id).Ring);
        Assert.Equal("sbom_gate_holds", owner.Detail);
        Assert.Equal(["canary", "canary"], block.Rings);
    }

    [Fact]
    public async Task A_clean_sbom_lets_the_build_advance_past_canary()
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = Driver(promotion: new FakePromotionGate(new PromotionVerdict(true, "clean", [])));
        Assert.True((await driver.ProposeAsync(_version, "stable", "owner", Ct)).Applied);
        Assert.True((await driver.StartAsync(_id, "owner", Ct)).Applied);
        _time.Advance(TimeSpan.FromHours(25));

        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal("early", _store.Row(_id).Ring);
    }

    private async Task<RolloutDriver> RollingAsync(RolloutOptions? options = null)
    {
        RolloutDriver driver = Driver(options);
        Assert.True((await driver.ProposeAsync(_version, "stable", "owner", Ct)).Applied);
        Assert.True((await driver.StartAsync(_id, "owner", Ct)).Applied);
        return driver;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void HealthyEverywhere()
    {
        _signals.Cohort = FakeSignals.Healthy;
        _signals.Baseline = FakeSignals.Healthy;
    }

    /// <summary>A previous complete build gives the baseline the rate rules need.</summary>
    private void PreviousBuild()
    {
        _store.TryInsertAsync(new RolloutRecord("stable:0.1.0", "0.1.0", "stable", "broad", RolloutStatuses.Complete, _time.GetUtcNow().AddDays(-30), null, "{}", null, false, 1), Ct).AsTask().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Propose_creates_a_candidate_on_the_canary_ring_and_audits_it()
    {
        RolloutResult result = await Driver().ProposeAsync(_version, "stable", "owner", Ct);

        Assert.True(result.Applied);
        Assert.Equal((RolloutStatuses.Candidate, "canary"), (result.Record!.Status, result.Record.Ring));
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.proposed");
        Assert.Equal(RolloutRefusals.AlreadyExists, (await Driver().ProposeAsync(_version, "stable", "owner", Ct)).Refusal);
        Assert.Equal(RolloutRefusals.InvalidInput, (await Driver().ProposeAsync("bad version!", "stable", "owner", Ct)).Refusal);
        Assert.Equal(RolloutRefusals.InvalidInput, (await Driver().ProposeAsync(_version, "alpha", "owner", Ct)).Refusal);
    }

    [Fact]
    public async Task A_healthy_ring_holds_until_the_probation_is_over_then_the_build_walks_all_three_rings_and_completes()
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = await RollingAsync();

        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(RolloutOutcomes.HeldProbation, (await driver.EvaluateAsync(_id, Ct)).Outcome);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal("early", _store.Row(_id).Ring);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal("broad", _store.Row(_id).Ring);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Completed, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal(RolloutStatuses.Complete, _store.Row(_id).Status);
        Assert.Equal(2, _audit.Entries.Count(e => e.Kind == "rollout.ring_advanced"));
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.completed");
    }

    [Fact]
    public async Task No_signal_data_holds_the_ring_and_never_clears_it()
    {
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromDays(10));

        Assert.Equal(RolloutOutcomes.HeldNoSignal, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal("canary", _store.Row(_id).Ring);

        RolloutDriver noSource = Driver(signals: false);
        Assert.Equal(RolloutOutcomes.HeldNoSignal, (await noSource.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal(RolloutStatuses.Rolling, _store.Row(_id).Status);
    }

    [Fact]
    public async Task A_cohort_with_no_baseline_is_insufficient_data_and_only_the_owner_moves_it()
    {
        _signals.Cohort = FakeSignals.Healthy;
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromHours(25));

        Assert.Equal(RolloutOutcomes.HeldInsufficient, (await driver.EvaluateAsync(_id, Ct)).Outcome);

        RolloutResult advanced = await driver.AdvanceAsync(_id, "owner", "first_build_no_baseline", Ct);
        Assert.True(advanced.Applied);
        Assert.Equal("early", _store.Row(_id).Ring);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.ring_advanced" && e.Actor == "owner" && e.Payload.Contains("first_build_no_baseline", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_owner_override_still_waits_for_the_probation()
    {
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromHours(1));

        RolloutResult refused = await driver.AdvanceAsync(_id, "owner", "too_soon", Ct);

        Assert.Equal((RolloutRefusals.WrongState, "probation_not_over"), (refused.Refusal, refused.Detail));
        Assert.Equal("canary", _store.Row(_id).Ring);
    }

    [Fact]
    public async Task A_tripped_rule_halts_the_build_audits_it_and_alerts_the_owner_once()
    {
        PreviousBuild();
        _signals.Cohort = FakeSignals.WithRedProbe;
        _signals.Baseline = FakeSignals.Healthy;
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromMinutes(5));

        RolloutEvaluation result = await driver.EvaluateAsync(_id, Ct);

        Assert.Equal(RolloutOutcomes.Halted, result.Outcome);
        RolloutRecord row = _store.Row(_id);
        Assert.Equal(RolloutStatuses.Halted, row.Status);
        Assert.NotNull(row.HaltDecisionJson);
        Assert.True(row.HaltAlerted);
        RolloutAlert alert = Assert.Single(_alerts.Sent);
        Assert.Equal((RolloutAlertKinds.Halted, _id, "canary", false), (alert.Kind, alert.ReleaseId, alert.Ring, alert.ManualRollbackOffered));
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.halted");

        // A later tick does not alert again, and does not move the halted build.
        Assert.Equal(RolloutOutcomes.Idle, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Single(_alerts.Sent);
    }

    [Fact]
    public async Task A_halt_alert_that_failed_is_retried_on_the_next_tick()
    {
        PreviousBuild();
        _signals.Cohort = FakeSignals.WithRedProbe;
        _signals.Baseline = FakeSignals.Healthy;
        RolloutDriver driver = await RollingAsync();
        _alerts.Fail = true;

        await driver.EvaluateAsync(_id, Ct);
        Assert.False(_store.Row(_id).HaltAlerted);

        _alerts.Fail = false;
        IReadOnlyList<RolloutEvaluation> tick = await driver.EvaluateAllAsync(Ct);

        Assert.Single(tick);
        Assert.True(_store.Row(_id).HaltAlerted);
        Assert.Single(_alerts.Sent);
    }

    [Fact]
    public async Task A_halt_in_the_broad_ring_carries_the_manual_rollback_offer()
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = await RollingAsync();
        for (int i = 0; i < 2; i++)
        {
            _time.Advance(TimeSpan.FromHours(25));
            await driver.EvaluateAsync(_id, Ct);
        }

        Assert.Equal("broad", _store.Row(_id).Ring);
        _signals.Cohort = FakeSignals.WithRedProbe;
        _time.Advance(TimeSpan.FromHours(2));
        await driver.EvaluateAsync(_id, Ct);

        Assert.True(Assert.Single(_alerts.Sent).ManualRollbackOffered);
    }

    [Fact]
    public async Task A_halted_version_cannot_be_proposed_again_on_any_channel()
    {
        RolloutDriver driver = await RollingAsync();
        Assert.True((await driver.HaltAsync(_id, "owner", "bad_migration", Ct)).Applied);

        RolloutResult again = await Driver().ProposeAsync(_version, "beta", "owner", Ct);

        Assert.Equal(RolloutRefusals.VersionHalted, again.Refusal);
    }

    [Fact]
    public async Task A_manual_halt_needs_a_rolling_build_and_a_code_reason()
    {
        RolloutDriver driver = Driver();
        await driver.ProposeAsync(_version, "stable", "owner", Ct);

        Assert.Equal(RolloutRefusals.WrongState, (await driver.HaltAsync(_id, "owner", "reason", Ct)).Refusal);
        await driver.StartAsync(_id, "owner", Ct);
        Assert.Equal(RolloutRefusals.InvalidInput, (await driver.HaltAsync(_id, "owner", "free text with spaces", Ct)).Refusal);
        Assert.True((await driver.HaltAsync(_id, "owner", "owner_halt", Ct)).Applied);
        Assert.Equal("halted:owner_halt", _store.Row(_id).HaltReason);
    }

    [Fact]
    public async Task Resume_without_an_approval_leaves_the_build_halted()
    {
        RolloutDriver driver = await RollingAsync();
        await driver.HaltAsync(_id, "owner", "owner_halt", Ct);
        _gate.Refusal = "approval_pending";

        RolloutResult pending = await driver.ResumeAsync(_id, "owner", _approver, "fixed_in_0_2_1", Ct);

        Assert.Equal((RolloutRefusals.ApprovalRequired, "approval_pending"), (pending.Refusal, pending.Detail));
        Assert.Equal(RolloutStatuses.Halted, _store.Row(_id).Status);
        Assert.NotNull(_store.Row(_id).HaltReason);
        Assert.DoesNotContain(_audit.Entries, e => e.Kind == "rollout.resumed");
    }

    [Fact]
    public async Task Resume_without_the_control_or_without_a_gate_is_refused()
    {
        RolloutDriver driver = await RollingAsync();
        await driver.HaltAsync(_id, "owner", "owner_halt", Ct);

        _gate.Refusal = "missing_control";
        Assert.Equal("missing_control", (await driver.ResumeAsync(_id, "owner", new HashSet<string>(), "why", Ct)).Detail);

        RolloutDriver noGate = Driver(gate: false);
        RolloutResult refused = await noGate.ResumeAsync(_id, "owner", _approver, "why", Ct);
        Assert.Equal((RolloutRefusals.ApprovalRequired, "approval_unavailable"), (refused.Refusal, refused.Detail));
        Assert.Equal(RolloutStatuses.Halted, _store.Row(_id).Status);
    }

    [Fact]
    public async Task An_approved_resume_returns_the_build_to_rolling_with_the_decision_in_the_audit_entry()
    {
        RolloutDriver driver = await RollingAsync();
        await driver.HaltAsync(_id, "owner", "owner_halt", Ct);
        _gate.Refusal = null;

        RolloutResult resumed = await driver.ResumeAsync(_id, "owner", _approver, "fixed_in_0_2_1", Ct);

        Assert.True(resumed.Applied);
        RolloutRecord row = _store.Row(_id);
        Assert.Equal((RolloutStatuses.Rolling, "canary", null), (row.Status, row.Ring, row.HaltReason));
        Assert.NotNull(_gate.Seen);
        AuditEntryText(_audit, "rollout.resumed", _gate.Seen!.Decision.Digest, "appr-1", "fixed_in_0_2_1");
        Assert.Equal(RolloutAlertKinds.Resumed, _alerts.Sent[^1].Kind);
    }

    private static void AuditEntryText(FakeAudit audit, string kind, params string[] fragments)
    {
        Bazaar.Server.Security.Audit.AuditEntry entry = Assert.Single(audit.Entries, e => e.Kind == kind);
        foreach (string fragment in fragments)
        {
            Assert.Contains(fragment, entry.Payload, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_build_halted_before_it_started_cannot_resume()
    {
        RolloutDriver driver = Driver();
        await driver.ProposeAsync(_version, "stable", "owner", Ct);
        RolloutRecord row = _store.Row(_id);
        await _store.TryReplaceAsync(row with { Status = RolloutStatuses.Halted, HaltReason = "halted:manual" }, row.Revision, Ct);
        _gate.Refusal = null;

        Assert.Equal(RolloutRefusals.NotResumable, (await driver.ResumeAsync(_id, "owner", _approver, "why", Ct)).Refusal);
    }

    [Fact]
    public async Task A_gate_the_operator_switched_off_skips_the_cohort_but_keeps_the_probation()
    {
        RolloutOptions options = new() { DisabledGates = new HashSet<string>(["stable:canary"], StringComparer.Ordinal) };
        RolloutDriver driver = await RollingAsync(options);

        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(RolloutOutcomes.HeldProbation, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.ring_advanced" && e.Payload.Contains("\"gateSkipped\":true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_store_that_is_down_moves_nothing()
    {
        RolloutDriver driver = await RollingAsync();
        _store.Down = true;

        Assert.Equal(RolloutRefusals.StoreUnavailable, (await driver.ProposeAsync("0.3.0", "stable", "owner", Ct)).Refusal);
        Assert.Equal(RolloutOutcomes.StoreUnavailable, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal(RolloutOutcomes.StoreUnavailable, Assert.Single(await driver.EvaluateAllAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task A_stale_writer_loses_and_changes_nothing()
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromHours(25));
        RolloutRecord row = _store.Row(_id);
        // Another writer moves the revision between the read and the save.
        await _store.TryReplaceAsync(row, row.Revision, Ct);
        _signals.Cohort = (v, r, s, e) =>
        {
            RolloutRecord current = _store.Row(_id);
            _store.TryReplaceAsync(current, current.Revision, Ct).AsTask().GetAwaiter().GetResult();
            return FakeSignals.Healthy(v, r, s, e);
        };

        Assert.Equal(RolloutOutcomes.Conflict, (await driver.EvaluateAsync(_id, Ct)).Outcome);
        Assert.Equal("canary", _store.Row(_id).Ring);
    }

    private async Task<RolloutDriver> HaltedInAsync(string ring, bool withRollback = true)
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = withRollback ? await RollingAsync() : Driver(rollback: false);
        if (!withRollback)
        {
            await driver.ProposeAsync(_version, "stable", "owner", Ct);
            await driver.StartAsync(_id, "owner", Ct);
        }

        if (ring != "canary")
        {
            _time.Advance(TimeSpan.FromHours(25));
            await driver.EvaluateAsync(_id, Ct);
        }

        if (ring == "broad")
        {
            _time.Advance(TimeSpan.FromHours(25));
            await driver.EvaluateAsync(_id, Ct);
        }

        Assert.Equal(ring, _store.Row(_id).Ring);
        _signals.Cohort = FakeSignals.WithRedProbe;
        _time.Advance(TimeSpan.FromHours(2));
        await driver.EvaluateAsync(_id, Ct);
        return driver;
    }

    [Fact]
    public async Task A_halt_in_the_canary_ring_requests_a_rollback_of_canary_installs()
    {
        await HaltedInAsync("canary");

        RolloutRollbackRequest request = Assert.Single(_rollback.Requests);
        Assert.Equal(_id, request.ReleaseId);
        Assert.Equal(["canary"], request.Rings);
        Assert.False(_store.Row(_id).RollbackPending);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.rollback_requested");
    }

    [Fact]
    public async Task A_halt_in_the_early_ring_rolls_back_canary_and_early()
    {
        await HaltedInAsync("early");

        Assert.Equal(["canary", "early"], Assert.Single(_rollback.Requests).Rings);
    }

    [Fact]
    public async Task A_halt_in_the_broad_ring_never_rolls_back_and_offers_the_manual_rollback()
    {
        await HaltedInAsync("broad");

        Assert.Empty(_rollback.Requests);
        Assert.False(_store.Row(_id).RollbackPending);
        Assert.True(Assert.Single(_alerts.Sent).ManualRollbackOffered);
    }

    [Fact]
    public async Task A_rollback_that_is_not_accepted_stays_pending_and_is_asked_again_each_tick()
    {
        _rollback.Answer = RolloutRollbackOutcome.Waiting;
        RolloutDriver driver = await HaltedInAsync("canary");
        Assert.True(_store.Row(_id).RollbackPending);

        _rollback.Throw = true;
        await driver.EvaluateAllAsync(Ct);
        Assert.True(_store.Row(_id).RollbackPending);

        _rollback.Throw = false;
        _rollback.Answer = RolloutRollbackOutcome.Accepted;
        Assert.Single(await driver.EvaluateAllAsync(Ct));
        Assert.False(_store.Row(_id).RollbackPending);
        Assert.Equal(1, _audit.Entries.Count(e => e.Kind == "rollout.rollback_requested"));
        Assert.Empty(await driver.EvaluateAllAsync(Ct));
    }

    [Fact]
    public async Task With_no_requester_composed_the_halt_is_audited_as_unrolled_and_nothing_stays_pending()
    {
        await HaltedInAsync("canary", withRollback: false);

        Assert.False(_store.Row(_id).RollbackPending);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.rollback_unavailable");
    }

    [Fact]
    public async Task Switching_auto_rollback_off_for_canary_requests_nothing()
    {
        RolloutOptions options = RolloutOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Rollout:AutoRollbackRings"] = "early" }).Build().GetSection(RolloutOptions.SectionName));
        PreviousBuild();
        _signals.Cohort = FakeSignals.WithRedProbe;
        _signals.Baseline = FakeSignals.Healthy;
        RolloutDriver driver = Driver(options);
        await driver.ProposeAsync(_version, "stable", "owner", Ct);
        await driver.StartAsync(_id, "owner", Ct);
        _time.Advance(TimeSpan.FromMinutes(5));
        await driver.EvaluateAsync(_id, Ct);

        Assert.Equal(RolloutStatuses.Halted, _store.Row(_id).Status);
        Assert.Empty(_rollback.Requests);
    }

    [Fact]
    public async Task A_declined_rollback_stops_being_asked_and_is_audited()
    {
        _rollback.Answer = RolloutRollbackOutcome.Declined;
        RolloutDriver driver = await HaltedInAsync("canary");

        Assert.False(_store.Row(_id).RollbackPending);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.rollback_declined");
        Assert.DoesNotContain(_audit.Entries, e => e.Kind == "rollout.rollback_requested");
        await driver.EvaluateAllAsync(Ct);
        Assert.Single(_rollback.Requests);
    }

    [Fact]
    public async Task A_resume_clears_a_pending_rollback()
    {
        _rollback.Answer = RolloutRollbackOutcome.Waiting;
        RolloutDriver driver = await HaltedInAsync("canary");
        _gate.Refusal = null;

        Assert.True((await driver.ResumeAsync(_id, "owner", _approver, "fixed", Ct)).Applied);

        Assert.False(_store.Row(_id).RollbackPending);
    }
}

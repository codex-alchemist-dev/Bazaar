using Bazaar.Server.Rollout;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Rollout.Tests;

public class RolloutDriverTests
{
    private const string Version = "0.2.0+abc1234";
    private const string Id = "stable:0.2.0_abc1234";
    private static readonly HashSet<string> Approver = new(["kodo.runbook.approve"], StringComparer.Ordinal);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeStore _store = new();
    private readonly FakeSignals _signals = new();
    private readonly FakeAlerts _alerts = new();
    private readonly FakeAudit _audit = new();
    private readonly FakeResumeGate _gate = new();

    private RolloutDriver Driver(RolloutOptions? options = null, bool signals = true, bool gate = true) =>
        new(_store, options ?? new RolloutOptions(), _time, NullLogger<RolloutDriver>.Instance, signals ? _signals : null, _alerts, _audit, gate ? _gate : null);

    private async Task<RolloutDriver> RollingAsync(RolloutOptions? options = null)
    {
        RolloutDriver driver = Driver(options);
        Assert.True((await driver.ProposeAsync(Version, "stable", "owner", Ct)).Applied);
        Assert.True((await driver.StartAsync(Id, "owner", Ct)).Applied);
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
        RolloutResult result = await Driver().ProposeAsync(Version, "stable", "owner", Ct);

        Assert.True(result.Applied);
        Assert.Equal((RolloutStatuses.Candidate, "canary"), (result.Record!.Status, result.Record.Ring));
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.proposed");
        Assert.Equal(RolloutRefusals.AlreadyExists, (await Driver().ProposeAsync(Version, "stable", "owner", Ct)).Refusal);
        Assert.Equal(RolloutRefusals.InvalidInput, (await Driver().ProposeAsync("bad version!", "stable", "owner", Ct)).Refusal);
        Assert.Equal(RolloutRefusals.InvalidInput, (await Driver().ProposeAsync(Version, "alpha", "owner", Ct)).Refusal);
    }

    [Fact]
    public async Task A_healthy_ring_holds_until_the_probation_is_over_then_the_build_walks_all_three_rings_and_completes()
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = await RollingAsync();

        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(RolloutOutcomes.HeldProbation, (await driver.EvaluateAsync(Id, Ct)).Outcome);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal("early", _store.Row(Id).Ring);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal("broad", _store.Row(Id).Ring);

        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Completed, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal(RolloutStatuses.Complete, _store.Row(Id).Status);
        Assert.Equal(2, _audit.Entries.Count(e => e.Kind == "rollout.ring_advanced"));
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.completed");
    }

    [Fact]
    public async Task No_signal_data_holds_the_ring_and_never_clears_it()
    {
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromDays(10));

        Assert.Equal(RolloutOutcomes.HeldNoSignal, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal("canary", _store.Row(Id).Ring);

        RolloutDriver noSource = Driver(signals: false);
        Assert.Equal(RolloutOutcomes.HeldNoSignal, (await noSource.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal(RolloutStatuses.Rolling, _store.Row(Id).Status);
    }

    [Fact]
    public async Task A_cohort_with_no_baseline_is_insufficient_data_and_only_the_owner_moves_it()
    {
        _signals.Cohort = FakeSignals.Healthy;
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromHours(25));

        Assert.Equal(RolloutOutcomes.HeldInsufficient, (await driver.EvaluateAsync(Id, Ct)).Outcome);

        RolloutResult advanced = await driver.AdvanceAsync(Id, "owner", "first_build_no_baseline", Ct);
        Assert.True(advanced.Applied);
        Assert.Equal("early", _store.Row(Id).Ring);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.ring_advanced" && e.Actor == "owner" && e.Payload.Contains("first_build_no_baseline", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_owner_override_still_waits_for_the_probation()
    {
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromHours(1));

        RolloutResult refused = await driver.AdvanceAsync(Id, "owner", "too_soon", Ct);

        Assert.Equal((RolloutRefusals.WrongState, "probation_not_over"), (refused.Refusal, refused.Detail));
        Assert.Equal("canary", _store.Row(Id).Ring);
    }

    [Fact]
    public async Task A_tripped_rule_halts_the_build_audits_it_and_alerts_the_owner_once()
    {
        PreviousBuild();
        _signals.Cohort = FakeSignals.WithRedProbe;
        _signals.Baseline = FakeSignals.Healthy;
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromMinutes(5));

        RolloutEvaluation result = await driver.EvaluateAsync(Id, Ct);

        Assert.Equal(RolloutOutcomes.Halted, result.Outcome);
        RolloutRecord row = _store.Row(Id);
        Assert.Equal(RolloutStatuses.Halted, row.Status);
        Assert.NotNull(row.HaltDecisionJson);
        Assert.True(row.HaltAlerted);
        RolloutAlert alert = Assert.Single(_alerts.Sent);
        Assert.Equal((RolloutAlertKinds.Halted, Id, "canary", false), (alert.Kind, alert.ReleaseId, alert.Ring, alert.ManualRollbackOffered));
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.halted");

        // A later tick does not alert again, and does not move the halted build.
        Assert.Equal(RolloutOutcomes.Idle, (await driver.EvaluateAsync(Id, Ct)).Outcome);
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

        await driver.EvaluateAsync(Id, Ct);
        Assert.False(_store.Row(Id).HaltAlerted);

        _alerts.Fail = false;
        IReadOnlyList<RolloutEvaluation> tick = await driver.EvaluateAllAsync(Ct);

        Assert.Single(tick);
        Assert.True(_store.Row(Id).HaltAlerted);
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
            await driver.EvaluateAsync(Id, Ct);
        }

        Assert.Equal("broad", _store.Row(Id).Ring);
        _signals.Cohort = FakeSignals.WithRedProbe;
        _time.Advance(TimeSpan.FromHours(2));
        await driver.EvaluateAsync(Id, Ct);

        Assert.True(Assert.Single(_alerts.Sent).ManualRollbackOffered);
    }

    [Fact]
    public async Task A_halted_version_cannot_be_proposed_again_on_any_channel()
    {
        RolloutDriver driver = await RollingAsync();
        Assert.True((await driver.HaltAsync(Id, "owner", "bad_migration", Ct)).Applied);

        RolloutResult again = await Driver().ProposeAsync(Version, "beta", "owner", Ct);

        Assert.Equal(RolloutRefusals.VersionHalted, again.Refusal);
    }

    [Fact]
    public async Task A_manual_halt_needs_a_rolling_build_and_a_code_reason()
    {
        RolloutDriver driver = Driver();
        await driver.ProposeAsync(Version, "stable", "owner", Ct);

        Assert.Equal(RolloutRefusals.WrongState, (await driver.HaltAsync(Id, "owner", "reason", Ct)).Refusal);
        await driver.StartAsync(Id, "owner", Ct);
        Assert.Equal(RolloutRefusals.InvalidInput, (await driver.HaltAsync(Id, "owner", "free text with spaces", Ct)).Refusal);
        Assert.True((await driver.HaltAsync(Id, "owner", "owner_halt", Ct)).Applied);
        Assert.Equal("halted:owner_halt", _store.Row(Id).HaltReason);
    }

    [Fact]
    public async Task Resume_without_an_approval_leaves_the_build_halted()
    {
        RolloutDriver driver = await RollingAsync();
        await driver.HaltAsync(Id, "owner", "owner_halt", Ct);
        _gate.Refusal = "approval_pending";

        RolloutResult pending = await driver.ResumeAsync(Id, "owner", Approver, "fixed_in_0_2_1", Ct);

        Assert.Equal((RolloutRefusals.ApprovalRequired, "approval_pending"), (pending.Refusal, pending.Detail));
        Assert.Equal(RolloutStatuses.Halted, _store.Row(Id).Status);
        Assert.NotNull(_store.Row(Id).HaltReason);
        Assert.DoesNotContain(_audit.Entries, e => e.Kind == "rollout.resumed");
    }

    [Fact]
    public async Task Resume_without_the_control_or_without_a_gate_is_refused()
    {
        RolloutDriver driver = await RollingAsync();
        await driver.HaltAsync(Id, "owner", "owner_halt", Ct);

        _gate.Refusal = "missing_control";
        Assert.Equal("missing_control", (await driver.ResumeAsync(Id, "owner", new HashSet<string>(), "why", Ct)).Detail);

        RolloutDriver noGate = Driver(gate: false);
        RolloutResult refused = await noGate.ResumeAsync(Id, "owner", Approver, "why", Ct);
        Assert.Equal((RolloutRefusals.ApprovalRequired, "approval_unavailable"), (refused.Refusal, refused.Detail));
        Assert.Equal(RolloutStatuses.Halted, _store.Row(Id).Status);
    }

    [Fact]
    public async Task An_approved_resume_returns_the_build_to_rolling_with_the_decision_in_the_audit_entry()
    {
        RolloutDriver driver = await RollingAsync();
        await driver.HaltAsync(Id, "owner", "owner_halt", Ct);
        _gate.Refusal = null;

        RolloutResult resumed = await driver.ResumeAsync(Id, "owner", Approver, "fixed_in_0_2_1", Ct);

        Assert.True(resumed.Applied);
        RolloutRecord row = _store.Row(Id);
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
        await driver.ProposeAsync(Version, "stable", "owner", Ct);
        RolloutRecord row = _store.Row(Id);
        await _store.TryReplaceAsync(row with { Status = RolloutStatuses.Halted, HaltReason = "halted:manual" }, row.Revision, Ct);
        _gate.Refusal = null;

        Assert.Equal(RolloutRefusals.NotResumable, (await driver.ResumeAsync(Id, "owner", Approver, "why", Ct)).Refusal);
    }

    [Fact]
    public async Task A_gate_the_operator_switched_off_skips_the_cohort_but_keeps_the_probation()
    {
        RolloutOptions options = new() { DisabledGates = new HashSet<string>(["stable:canary"], StringComparer.Ordinal) };
        RolloutDriver driver = await RollingAsync(options);

        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(RolloutOutcomes.HeldProbation, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        _time.Advance(TimeSpan.FromHours(25));
        Assert.Equal(RolloutOutcomes.Advanced, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Contains(_audit.Entries, e => e.Kind == "rollout.ring_advanced" && e.Payload.Contains("\"gateSkipped\":true", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_store_that_is_down_moves_nothing()
    {
        RolloutDriver driver = await RollingAsync();
        _store.Down = true;

        Assert.Equal(RolloutRefusals.StoreUnavailable, (await driver.ProposeAsync("0.3.0", "stable", "owner", Ct)).Refusal);
        Assert.Equal(RolloutOutcomes.StoreUnavailable, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal(RolloutOutcomes.StoreUnavailable, Assert.Single(await driver.EvaluateAllAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task A_stale_writer_loses_and_changes_nothing()
    {
        PreviousBuild();
        HealthyEverywhere();
        RolloutDriver driver = await RollingAsync();
        _time.Advance(TimeSpan.FromHours(25));
        RolloutRecord row = _store.Row(Id);
        // Another writer moves the revision between the read and the save.
        await _store.TryReplaceAsync(row, row.Revision, Ct);
        _signals.Cohort = (v, r, s, e) =>
        {
            RolloutRecord current = _store.Row(Id);
            _store.TryReplaceAsync(current, current.Revision, Ct).AsTask().GetAwaiter().GetResult();
            return FakeSignals.Healthy(v, r, s, e);
        };

        Assert.Equal(RolloutOutcomes.Conflict, (await driver.EvaluateAsync(Id, Ct)).Outcome);
        Assert.Equal("canary", _store.Row(Id).Ring);
    }
}

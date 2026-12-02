using Bazaar.Server.Reimport.Tests;
using Cdax.Core;
using static Bazaar.Server.Reimport.Tests.Harness;

namespace Bazaar.Server.Reimport.Tests;

/// <summary>The service flow of doc 76 section 6.7 against an in-memory target (section 14).</summary>
public sealed class ReimportServiceTests
{
    private static async Task<Env> ArrangeAsync(Action<Env>? configure = null)
    {
        var env = new Env();
        env.Task.Objects["t1"] = F(("title", "Ship"), ("due", "d1"), ("owner", "bob"));
        await env.SnapshotAsync(("t1", F(("title", "Ship"), ("due", "d1"), ("owner", "bob"))));
        configure?.Invoke(env);
        env.Build();
        return env;
    }

    // ---- tokens and snapshots: reject with no write -------------------------------------------------

    [Fact]
    public async Task A_source_with_no_token_is_rejected_with_no_write()
    {
        var env = await ArrangeAsync();
        var s = await env.Service.SubmitAsync(env.Submit(null, ("t1", F(("title", "New")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportSessionState.Failed, s.State);
        Assert.Equal(ReimportErrors.MissingToken, s.Error);
        Assert.Empty(env.Task.Writes);
        Assert.Equal("Ship", env.Task.Objects["t1"]["title"]);
        Assert.Contains(env.Audit.Entries, e => e.Kind == ReimportAuditKinds.TokenRejected);
    }

    [Fact]
    public async Task A_forged_or_swapped_token_is_rejected_with_no_write()
    {
        var env = await ArrangeAsync();
        var s = await env.Service.SubmitAsync(env.Submit(Guid.NewGuid().ToString("D"), ("t1", F(("title", "New")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportErrors.TokenRejected, s.Error);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task With_no_verifier_bound_every_token_is_rejected_fail_closed()
    {
        var env = new Env();
        env.Task.Objects["t1"] = F(("title", "Ship"));
        await env.SnapshotAsync(("t1", F(("title", "Ship"))));
        env.Build(verifier: new FailClosedSnapshotTokenVerifier());
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "New")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportErrors.TokenRejected, s.Error);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task An_expired_snapshot_is_rejected_with_no_write()
    {
        var env = new Env();
        env.Task.Objects["t1"] = F(("title", "Ship"));
        await env.Snapshots.PutAsync(new ReimportSnapshot(Guid.NewGuid(), env.TokenId, "export-run", "r", Start, Owner, Start.AddDays(1),
            [new SnapshotItem("task", "t1", "v0", F(("title", "Ship")))]), TestContext.Current.CancellationToken);
        env.Build();
        env.Clock.Now = Start.AddDays(2);
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "New")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportErrors.SnapshotExpired, s.Error);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task A_missing_snapshot_base_is_rejected_and_never_treated_as_overwrite_with_ours()
    {
        var env = new Env();
        env.Task.Objects["t1"] = F(("title", "Ship"));
        env.Build(); // token verifies, but no snapshot was recorded for it
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "New")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportErrors.MissingSnapshot, s.Error);
        Assert.Empty(env.Task.Writes);
        Assert.Equal("Ship", env.Task.Objects["t1"]["title"]);
    }

    [Fact]
    public async Task A_refused_content_scan_writes_nothing()
    {
        var env = new Env();
        env.Task.Objects["t1"] = F(("title", "Ship"));
        await env.SnapshotAsync(("t1", F(("title", "Ship"))));
        env.Build(scanner: new AllowScanner(clean: false));
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "New")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportErrors.ScanRefused, s.Error);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task The_default_scanner_refuses_until_one_is_bound()
    {
        var verdict = await new FailClosedContentScanner().ScanAsync(new ReimportSubmission(Alice, "t", "h", []), TestContext.Current.CancellationToken);
        Assert.False(verdict.Clean);
    }

    // ---- diff and commit ----------------------------------------------------------------------------

    [Fact]
    public async Task A_clean_change_is_applied_through_the_target_with_attribution()
    {
        var env = await ArrangeAsync();
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "Ship it")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportSessionState.Complete, s.State);
        Assert.Equal(1, s.FieldsApplied);
        Assert.Equal("Ship it", env.Task.Objects["t1"]["title"]);
        var write = Assert.Single(env.Task.Writes);
        Assert.Equal(Alice, write.Actor);
        Assert.Equal("reimport:" + s.SessionId.ToString("D"), write.Via);
    }

    [Fact]
    public async Task Resubmitting_the_same_source_applies_zero_fields_and_creates_no_conflicts()
    {
        var env = await ArrangeAsync();
        var record = ("t1", F(("title", "Ship it"), ("due", "d2")), (string?)null);
        var first = await env.Service.SubmitAsync(env.Submit(env.Token, record), TestContext.Current.CancellationToken);
        var second = await env.Service.SubmitAsync(env.Submit(env.Token, record), TestContext.Current.CancellationToken);
        Assert.Equal(2, first.FieldsApplied);
        Assert.Equal(0, second.FieldsApplied);
        Assert.Equal(0, second.ConflictsTotal);
        Assert.Equal(ReimportSessionState.Complete, second.State);
        Assert.Single(env.Task.Writes);
    }

    [Fact]
    public async Task A_stale_source_never_reverts_a_newer_change_of_ours()
    {
        var env = await ArrangeAsync(e => e.Task.Objects["t1"]["title"] = "Ship v2");
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "Ship")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(0, s.FieldsApplied);
        Assert.Equal("Ship v2", env.Task.Objects["t1"]["title"]);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task A_conflict_keeps_ours_and_commits_the_clean_fields_first()
    {
        var env = await ArrangeAsync(e => e.Task.Objects["t1"]["due"] = "d-ours");
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "Ship it"), ("due", "d-theirs")), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportSessionState.AwaitingReview, s.State);
        Assert.Equal(1, s.ConflictsOpen);
        Assert.Equal("Ship it", env.Task.Objects["t1"]["title"]);
        Assert.Equal("d-ours", env.Task.Objects["t1"]["due"]);
        var c = Assert.Single(s.Conflicts);
        Assert.Equal(("due", "d1", "d-ours", "d-theirs"), (c.Field, c.Base, c.Ours, c.Theirs));
    }

    [Fact]
    public async Task With_commit_clean_first_off_nothing_is_written_until_the_conflicts_are_decided()
    {
        var env = await ArrangeAsync(e =>
        {
            e.Task.Objects["t1"]["due"] = "d-ours";
            e.Settings.CommitCleanFirst = false;
        });
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "Ship it"), ("due", "d-theirs")), null)), TestContext.Current.CancellationToken);
        Assert.Empty(env.Task.Writes);
        var decided = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.KeepOurs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.Applied, decided.Outcome);
        var done = await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken);
        Assert.Equal(ReimportSessionState.Complete, done!.State);
        Assert.Equal("Ship it", env.Task.Objects["t1"]["title"]);
        Assert.Equal("d-ours", env.Task.Objects["t1"]["due"]);
    }

    [Fact]
    public async Task An_uncoercible_theirs_value_is_reported_on_the_session_and_not_written()
    {
        var env = new Env();
        env.Task.Objects["t1"] = F(("n", "1"));
        await env.SnapshotAsync(("t1", F(("n", "1"))));
        env.Build();
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("n", "NOT-A-NUMBER")), null)), TestContext.Current.CancellationToken);
        var rejected = Assert.Single(s.Rejected);
        Assert.Equal("n", rejected.Field);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task Objects_outside_the_snapshot_unknown_kinds_and_read_only_targets_are_reported_not_written()
    {
        var env = await ArrangeAsync(e => e.Task.ReadOnlyIds.Add("t1"));
        var s = await env.Service.SubmitAsync(new ReimportSubmission(Alice, env.Token, "h",
        [
            new ReimportRecord("task", "t1", F(("title", "x"))),
            new ReimportRecord("task", "ghost", F(("title", "x"))),
            new ReimportRecord("nope", "z", F(("title", "x"))),
        ]), TestContext.Current.CancellationToken);
        Assert.Equal(3, s.Rejected.Count);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task A_session_over_the_conflict_cap_is_failed_and_writes_nothing()
    {
        var env = new Env();
        var baseline = Enumerable.Range(0, 150).ToDictionary(i => "f" + i, _ => (string?)"1");
        env.Task.Objects["t1"] = baseline.ToDictionary(kv => kv.Key, _ => (string?)"ours");
        await env.SnapshotAsync(("t1", baseline));
        env.Settings.MaxConflictsPerSession = 100;
        env.Build();
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", baseline.ToDictionary(kv => kv.Key, _ => (string?)"theirs"), null)), TestContext.Current.CancellationToken);
        Assert.Equal(ReimportErrors.TooManyConflicts, s.Error);
        Assert.Empty(env.Task.Writes);
    }

    // ---- decisions ----------------------------------------------------------------------------------

    private static async Task<(Env Env, ReimportSession Session)> ConflictedAsync(Action<Env>? configure = null)
    {
        var env = await ArrangeAsync(e =>
        {
            e.Task.Objects["t1"]["due"] = "d-ours";
            configure?.Invoke(e);
        });
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("due", "d-theirs")), "g1")), TestContext.Current.CancellationToken);
        return (env, s);
    }

    [Fact]
    public async Task Take_theirs_writes_the_incoming_value_and_records_the_decider()
    {
        var (env, s) = await ConflictedAsync();
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.Applied, r.Outcome);
        Assert.Equal("d-theirs", env.Task.Objects["t1"]["due"]);
        Assert.Equal(Owner, r.Conflict!.DecidedBy);
        Assert.Equal(ReimportSessionState.Complete, (await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken))!.State);
    }

    [Fact]
    public async Task Keep_ours_writes_nothing_and_still_needs_a_decision_record()
    {
        var (env, s) = await ConflictedAsync();
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.KeepOurs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictState.Resolved, r.Conflict!.State);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task A_manual_value_is_projected_and_written()
    {
        var (env, s) = await ConflictedAsync();
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.ManualValue, "  typed  "), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.Applied, r.Outcome);
        Assert.Equal("typed", env.Task.Objects["t1"]["due"]);
    }

    [Fact]
    public async Task A_manual_decision_without_a_value_is_invalid()
    {
        var (env, s) = await ConflictedAsync();
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.ManualValue), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.InvalidDecision, r.Outcome);
    }

    [Fact]
    public async Task A_conflict_cannot_be_decided_twice()
    {
        var (env, s) = await TwoGroupsAsync();
        var id = s.Conflicts[0].ConflictId;
        await env.Service.DecideAsync(id, new ConflictDecision(ConflictChoice.KeepOurs), Owner, null, TestContext.Current.CancellationToken);
        var again = await env.Service.DecideAsync(id, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.AlreadyDecided, again.Outcome);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task Ours_changing_after_the_diff_makes_the_conflict_stale_and_nothing_is_written()
    {
        var (env, s) = await ConflictedAsync();
        env.Task.Objects["t1"]["due"] = "d-ours-2"; // an agent edits the task while the human reviews
        var id = s.Conflicts[0].ConflictId;

        var first = await env.Service.DecideAsync(id, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.Stale, first.Outcome);
        Assert.Equal("d-ours-2", first.Conflict!.Ours);
        Assert.Empty(env.Task.Writes);
        Assert.Equal("d-ours-2", env.Task.Objects["t1"]["due"]);

        // Re-presented with the new ours, the human decides again and the decision applies.
        var second = await env.Service.DecideAsync(id, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.Applied, second.Outcome);
        Assert.Equal("d-theirs", env.Task.Objects["t1"]["due"]);
    }

    [Fact]
    public async Task A_target_refusal_is_shown_and_never_forced()
    {
        var (env, s) = await ConflictedAsync();
        env.Task.RefuseWithCode = "gate_refused";
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.TargetRefused, r.Outcome);
        Assert.Equal("d-ours", env.Task.Objects["t1"]["due"]);
        Assert.Equal(1, (await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken))!.ConflictsOpen);
    }

    [Fact]
    public async Task On_behalf_of_is_recorded_as_decider_plus_on_behalf_of_never_as_the_member()
    {
        var (env, s) = await ConflictedAsync();
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, Alice, TestContext.Current.CancellationToken);
        Assert.Equal(Owner, r.Conflict!.DecidedBy);
        Assert.Equal(Alice, r.Conflict.OnBehalfOf);
        var audit = Assert.Single(env.Audit.Entries, e => e.Kind == ReimportAuditKinds.ConflictDecided);
        Assert.Equal("user:owner", audit.Actor);
        Assert.Equal("user:alice", audit.OnBehalfOf);
        Assert.Equal("user:owner", env.Task.Writes[0].Actor.ToString());
    }

    [Fact]
    public async Task On_behalf_of_is_refused_when_the_setting_is_off_or_the_authorizer_denies()
    {
        var (env, s) = await ConflictedAsync(e => e.Settings.AllowOnBehalfOf = false);
        var off = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.KeepOurs), Owner, Alice, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.OnBehalfOfRefused, off.Outcome);

        var denied = new Env();
        denied.Task.Objects["t1"] = F(("due", "d-ours"));
        await denied.SnapshotAsync(("t1", F(("due", "d1"))));
        denied.Build(onBehalf: new FailClosedOnBehalfOfAuthorizer());
        var s2 = await denied.Service.SubmitAsync(denied.Submit(denied.Token, ("t1", F(("due", "d-theirs")), null)), TestContext.Current.CancellationToken);
        var r = await denied.Service.DecideAsync(s2.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.KeepOurs), Owner, Alice, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.OnBehalfOfRefused, r.Outcome);
    }

    [Fact]
    public async Task Audit_values_of_a_decision_are_hashes_not_plaintext()
    {
        var (env, s) = await ConflictedAsync();
        await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        var payload = Assert.Single(env.Audit.Entries, e => e.Kind == ReimportAuditKinds.ConflictDecided).Payload;
        Assert.DoesNotContain("d-theirs", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("d-ours", payload, StringComparison.Ordinal);
        Assert.Contains("theirs_hash", payload, StringComparison.Ordinal);
    }

    // ---- grouped review: no silent accept-all -------------------------------------------------------

    private static async Task<(Env Env, ReimportSession Session)> TwoGroupsAsync()
    {
        var env = new Env();
        env.Task.Objects["a"] = F(("v", "ours"));
        env.Task.Objects["b"] = F(("v", "ours"));
        await env.SnapshotAsync(("a", F(("v", "base"))), ("b", F(("v", "base"))));
        env.Build();
        var s = await env.Service.SubmitAsync(env.Submit(env.Token, ("a", F(("v", "theirs")), "g1"), ("b", F(("v", "theirs")), "g2")), TestContext.Current.CancellationToken);
        return (env, s);
    }

    [Fact]
    public async Task A_group_decision_without_the_exact_confirmation_decides_nothing()
    {
        var (env, s) = await TwoGroupsAsync();
        var none = await env.Service.DecideGroupAsync(s.SessionId, "g1", ConflictChoice.TakeTheirs, "g2", Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.GroupNotConfirmed, Assert.Single(none).Outcome);
        var empty = await env.Service.DecideGroupAsync(s.SessionId, "g1", ConflictChoice.TakeTheirs, "", Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.GroupNotConfirmed, Assert.Single(empty).Outcome);
        Assert.Empty(env.Task.Writes);
        Assert.Equal(2, (await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken))!.ConflictsOpen);
    }

    [Fact]
    public async Task A_confirmed_group_decision_covers_exactly_its_group()
    {
        var (env, s) = await TwoGroupsAsync();
        var results = await env.Service.DecideGroupAsync(s.SessionId, "g1", ConflictChoice.TakeTheirs, "g1", Owner, null, TestContext.Current.CancellationToken);
        Assert.Single(results);
        Assert.Equal("theirs", env.Task.Objects["a"]["v"]);
        Assert.Equal("ours", env.Task.Objects["b"]["v"]);
        var session = await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken);
        Assert.Equal(1, session!.ConflictsOpen);
        Assert.Equal(ReimportSessionState.AwaitingReview, session.State);
    }

    [Fact]
    public async Task A_group_cannot_take_a_manual_value()
    {
        var (env, s) = await TwoGroupsAsync();
        var r = await env.Service.DecideGroupAsync(s.SessionId, "g1", ConflictChoice.ManualValue, "g1", Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.InvalidDecision, Assert.Single(r).Outcome);
    }

    [Fact]
    public async Task No_path_resolves_a_conflict_without_a_decision_record()
    {
        var (env, s) = await TwoGroupsAsync();
        var committed = await env.Service.CommitAsync(s.SessionId, Owner, TestContext.Current.CancellationToken);
        Assert.Equal(ReimportSessionState.AwaitingReview, committed.State);
        Assert.All(committed.Conflicts, c => Assert.Equal(ConflictState.Open, c.State));
        Assert.Empty(env.Task.Writes);
    }

    // ---- sessions and audit -------------------------------------------------------------------------

    [Fact]
    public async Task An_expired_session_is_abandoned_and_refuses_decisions()
    {
        var (env, s) = await ConflictedAsync();
        env.Clock.Now = Start.AddDays(31);
        var r = await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.Equal(ConflictDecisionOutcome.SessionNotOpen, r.Outcome);
        Assert.Equal(ReimportSessionState.Abandoned, (await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken))!.State);
        Assert.Contains(env.Audit.Entries, e => e.Kind == ReimportAuditKinds.SessionAbandoned);
        Assert.Empty(env.Task.Writes);
    }

    [Fact]
    public async Task Every_audit_entry_names_a_principal_as_its_actor()
    {
        var (env, s) = await ConflictedAsync();
        await env.Service.DecideAsync(s.Conflicts[0].ConflictId, new ConflictDecision(ConflictChoice.TakeTheirs), Owner, null, TestContext.Current.CancellationToken);
        Assert.NotEmpty(env.Audit.Entries);
        Assert.All(env.Audit.Entries, e => Assert.True(Principal.TryParse(e.Actor, out _), e.Actor));
        var kinds = env.Audit.Entries.Select(e => e.Kind).ToHashSet();
        Assert.Contains(ReimportAuditKinds.Submitted, kinds);
        Assert.Contains(ReimportAuditKinds.Diffed, kinds);
        Assert.Contains(ReimportAuditKinds.ConflictDecided, kinds);
    }

    [Fact]
    public async Task A_commit_batch_is_audited_with_counts_and_a_hash_but_no_values()
    {
        var env = await ArrangeAsync();
        await env.Service.SubmitAsync(env.Submit(env.Token, ("t1", F(("title", "Secret title")), null)), TestContext.Current.CancellationToken);
        var batch = Assert.Single(env.Audit.Entries, e => e.Kind == ReimportAuditKinds.CommitBatch);
        Assert.Contains("batch_hash", batch.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret title", batch.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_closed_pane_loses_nothing_the_session_reads_back_with_its_conflicts()
    {
        var (env, s) = await ConflictedAsync();
        var again = await env.Service.GetAsync(s.SessionId, TestContext.Current.CancellationToken);
        Assert.Equal(s.SessionId, again!.SessionId);
        Assert.Single(again.Conflicts);
        Assert.Null(await env.Service.GetAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Open_sessions_are_listed_for_their_submitter_only_and_leave_once_expired()
    {
        var (env, s) = await ConflictedAsync();
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(s.SessionId, Assert.Single(await env.Service.ListOpenAsync(Alice, ct)).SessionId);
        Assert.Empty(await env.Service.ListOpenAsync(Owner, ct));

        env.Clock.Now = Start.AddDays(31);
        Assert.Empty(await env.Service.ListOpenAsync(Alice, ct));
        Assert.Contains(env.Audit.Entries, e => e.Kind == ReimportAuditKinds.SessionAbandoned);
    }
}

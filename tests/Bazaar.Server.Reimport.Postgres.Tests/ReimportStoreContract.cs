using Cdax.Core;

namespace Bazaar.Server.Reimport.Postgres.Tests;

/// <summary>The two stores under test and whatever backs them. Disposing the handle drops the backing state.</summary>
public sealed class StoreHandle(ISnapshotStore snapshots, IReimportSessionStore sessions, Func<ValueTask> dispose) : IAsyncDisposable
{
    public ISnapshotStore Snapshots { get; } = snapshots;

    public IReimportSessionStore Sessions { get; } = sessions;

    public ValueTask DisposeAsync() => dispose();
}

/// <summary>
/// The behaviour every snapshot and session store must show (doc 76 section 6.3). The in-memory stores and the Postgres stores both run
/// these tests, so the two cannot drift apart.
/// </summary>
public abstract class ReimportStoreContract
{
    protected static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    protected static readonly Principal Owner = Principal.User("owner");
    protected static readonly Principal Agent = Principal.Agent("charles");

    protected abstract Task<StoreHandle> OpenAsync(CancellationToken ct);

    public static ReimportSnapshot Snapshot(Guid? token = null, DateTimeOffset? expires = null) => new(
        Guid.NewGuid(), token ?? Guid.NewGuid(), "export-run", "run-1", T0, Owner, expires,
        [
            new SnapshotItem("kanban_task", "t-2", "v7", new Dictionary<string, string?> { ["title"] = "Two", ["due"] = null, ["note"] = string.Empty }),
            new SnapshotItem("kanban_task", "t-1", "v3", new Dictionary<string, string?> { ["title"] = "One \"quoted\" é" }),
        ]);

    public static ReimportSession Session(Guid? snapshotId, ReimportSessionState state = ReimportSessionState.AwaitingReview) => new(
        Guid.NewGuid(), snapshotId, Agent, state, 2, 3, 1, "sha-abc", T0, T0.AddDays(30));

    public static ReimportConflict Conflict(Guid sessionId, string field, string target = "t-1") =>
        new(Guid.NewGuid(), sessionId, "kanban_task", target, field, "base", "ours", "theirs", "group-a");

    private static void SameFields(IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> actual) =>
        Assert.Equal(expected.OrderBy(f => f.Key, StringComparer.Ordinal).ToList(), actual.OrderBy(f => f.Key, StringComparer.Ordinal).ToList());

    [Fact]
    public async Task Open_sessions_list_for_their_submitter_only_and_only_while_they_wait_for_review()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var waiting = Session(null);
        var diffed = Session(null, ReimportSessionState.Diffed) with { CreatedAt = T0.AddHours(1) };
        var done = Session(null, ReimportSessionState.Complete);
        var others = Session(null) with { SubmittedBy = Owner };
        foreach (var s in new[] { waiting, diffed, done, others })
        {
            await h.Sessions.SaveSessionAsync(s, ct);
        }

        var open = await h.Sessions.ListOpenAsync(Agent, ct);

        Assert.Equal([diffed.SessionId, waiting.SessionId], open.Select(s => s.SessionId));
        Assert.Equal([others.SessionId], (await h.Sessions.ListOpenAsync(Owner, ct)).Select(s => s.SessionId));
    }

    [Fact]
    public async Task A_snapshot_round_trips_by_token_with_its_items_and_actor()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var snapshot = Snapshot(expires: T0.AddDays(7));
        await h.Snapshots.PutAsync(snapshot, ct);

        var read = await h.Snapshots.GetByTokenAsync(snapshot.TokenId!.Value, ct);

        Assert.NotNull(read);
        Assert.Equal(snapshot.SnapshotId, read.SnapshotId);
        Assert.Equal(snapshot.TokenId, read.TokenId);
        Assert.Equal("export-run", read.SourceKind);
        Assert.Equal("run-1", read.SourceRef);
        Assert.Equal(T0, read.CreatedAt);
        Assert.Equal(Owner, read.CreatedBy);
        Assert.Equal(T0.AddDays(7), read.ExpiresAt);
        Assert.Equal(2, read.Items.Count);
        var two = Assert.Single(read.Items, i => i.TargetId == "t-2");
        Assert.Equal("v7", two.TargetVersion);
        SameFields(snapshot.Items.Single(i => i.TargetId == "t-2").Fields, two.Fields);
        var one = Assert.Single(read.Items, i => i.TargetId == "t-1");
        Assert.Equal("One \"quoted\" é", one.Fields["title"]);
    }

    [Fact]
    public async Task No_value_stays_different_from_the_empty_string_in_a_base()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var snapshot = Snapshot();
        await h.Snapshots.PutAsync(snapshot, ct);

        var read = await h.Snapshots.GetByTokenAsync(snapshot.TokenId!.Value, ct);

        var fields = Assert.Single(read!.Items, i => i.TargetId == "t-2").Fields;
        Assert.Null(fields["due"]);
        Assert.Equal(string.Empty, fields["note"]);
    }

    [Fact]
    public async Task An_unknown_token_has_no_snapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);

        Assert.Null(await h.Snapshots.GetByTokenAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task A_session_round_trips_with_its_rejected_fields_and_error()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var snapshot = Snapshot();
        await h.Snapshots.PutAsync(snapshot, ct);
        var session = Session(snapshot.SnapshotId) with
        {
            Rejected = [new RejectedField("kanban_task", "t-1", "due", "not a date", "not a date"), new RejectedField("kanban_task", "t-1", "estimate", null, "empty")],
            Error = null,
        };
        await h.Sessions.SaveSessionAsync(session, ct);

        var read = await h.Sessions.GetSessionAsync(session.SessionId, ct);

        Assert.NotNull(read);
        Assert.Equal(snapshot.SnapshotId, read.SnapshotId);
        Assert.Equal(Agent, read.SubmittedBy);
        Assert.Equal(ReimportSessionState.AwaitingReview, read.State);
        Assert.Equal((2, 3, 1), (read.FieldsApplied, read.ConflictsTotal, read.ConflictsOpen));
        Assert.Equal("sha-abc", read.SourceSha256);
        Assert.Equal(T0, read.CreatedAt);
        Assert.Equal(T0.AddDays(30), read.ExpiresAt);
        Assert.Empty(read.Conflicts);
        Assert.Equal(2, read.Rejected.Count);
        Assert.Contains(read.Rejected, r => r.Field == "due" && r.Value == "not a date" && r.Reason == "not a date");
        Assert.Contains(read.Rejected, r => r.Field == "estimate" && r.Value is null && r.Reason == "empty");
    }

    [Fact]
    public async Task A_rejection_before_any_snapshot_is_kept_with_its_stable_code()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var failed = Session(null, ReimportSessionState.Failed) with { Error = ReimportErrors.TokenRejected, FieldsApplied = 0, ConflictsTotal = 0, ConflictsOpen = 0 };
        await h.Sessions.SaveSessionAsync(failed, ct);

        var read = await h.Sessions.GetSessionAsync(failed.SessionId, ct);

        Assert.NotNull(read);
        Assert.Null(read.SnapshotId);
        Assert.Equal(ReimportSessionState.Failed, read.State);
        Assert.Equal(ReimportErrors.TokenRejected, read.Error);
    }

    [Fact]
    public async Task Every_session_state_survives_a_save()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        foreach (var state in Enum.GetValues<ReimportSessionState>())
        {
            var session = Session(null, state);
            await h.Sessions.SaveSessionAsync(session, ct);
            Assert.Equal(state, (await h.Sessions.GetSessionAsync(session.SessionId, ct))!.State);
        }
    }

    [Fact]
    public async Task Saving_a_session_again_replaces_its_state_counts_and_rejected_fields()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var session = Session(null) with { Rejected = [new RejectedField("kanban_task", "t-1", "due", "x", "bad")] };
        await h.Sessions.SaveSessionAsync(session, ct);

        await h.Sessions.SaveSessionAsync(session with { State = ReimportSessionState.Complete, ConflictsOpen = 0, FieldsApplied = 5, Rejected = [] }, ct);

        var read = await h.Sessions.GetSessionAsync(session.SessionId, ct);
        Assert.Equal(ReimportSessionState.Complete, read!.State);
        Assert.Equal((5, 0), (read.FieldsApplied, read.ConflictsOpen));
        Assert.Empty(read.Rejected);
    }

    [Fact]
    public async Task An_unknown_session_is_null()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);

        Assert.Null(await h.Sessions.GetSessionAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task Conflicts_round_trip_list_in_target_then_field_order_and_stay_per_session()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var a = Session(null);
        var b = Session(null);
        await h.Sessions.SaveSessionAsync(a, ct);
        await h.Sessions.SaveSessionAsync(b, ct);
        var c1 = Conflict(a.SessionId, "title", "t-2");
        var c2 = Conflict(a.SessionId, "due", "t-1");
        var c3 = Conflict(a.SessionId, "title", "t-1");
        await h.Sessions.SaveConflictsAsync([c1, c2, c3, Conflict(b.SessionId, "title")], ct);

        var listed = await h.Sessions.ListConflictsAsync(a.SessionId, ct);

        Assert.Equal([(c2.ConflictId), c3.ConflictId, c1.ConflictId], listed.Select(c => c.ConflictId));
        var read = await h.Sessions.GetConflictAsync(c1.ConflictId, ct);
        Assert.Equal(("base", "ours", "theirs", "group-a"), (read!.Base, read.Ours, read.Theirs, read.GroupKey));
        Assert.Equal(ConflictState.Open, read.State);
        Assert.Null(read.Choice);
        Assert.Null(read.DecidedBy);
        Assert.Null(await h.Sessions.GetConflictAsync(Guid.NewGuid(), ct));
    }

    [Fact]
    public async Task A_decision_keeps_its_choice_value_and_both_principals()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var session = Session(null);
        await h.Sessions.SaveSessionAsync(session, ct);
        var conflict = Conflict(session.SessionId, "title");
        await h.Sessions.SaveConflictsAsync([conflict], ct);

        var decided = conflict with
        {
            State = ConflictState.Resolved,
            Choice = ConflictChoice.ManualValue,
            ManualValue = "typed",
            DecidedBy = Agent,
            OnBehalfOf = Owner,
            DecidedAt = T0.AddHours(1),
        };
        await h.Sessions.SaveConflictsAsync([decided], ct);

        var read = await h.Sessions.GetConflictAsync(conflict.ConflictId, ct);
        Assert.Equal(ConflictState.Resolved, read!.State);
        Assert.Equal(ConflictChoice.ManualValue, read.Choice);
        Assert.Equal("typed", read.ManualValue);
        Assert.Equal(Agent, read.DecidedBy);
        Assert.Equal(Owner, read.OnBehalfOf);
        Assert.Equal(T0.AddHours(1), read.DecidedAt);
        Assert.Single(await h.Sessions.ListConflictsAsync(session.SessionId, ct));
    }

    [Fact]
    public async Task A_stale_conflict_keeps_the_new_ours_it_was_marked_against()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var session = Session(null);
        await h.Sessions.SaveSessionAsync(session, ct);
        var conflict = Conflict(session.SessionId, "title");
        await h.Sessions.SaveConflictsAsync([conflict], ct);

        await h.Sessions.SaveConflictsAsync([conflict with { State = ConflictState.Stale, Ours = "ours-2" }], ct);

        var read = await h.Sessions.GetConflictAsync(conflict.ConflictId, ct);
        Assert.Equal(ConflictState.Stale, read!.State);
        Assert.Equal("ours-2", read.Ours);
        Assert.Equal("theirs", read.Theirs);
    }

    [Fact]
    public async Task Every_choice_survives_a_save()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var session = Session(null);
        await h.Sessions.SaveSessionAsync(session, ct);
        foreach (var choice in Enum.GetValues<ConflictChoice>())
        {
            var c = Conflict(session.SessionId, "f-" + choice) with { State = ConflictState.Resolved, Choice = choice, DecidedBy = Owner, DecidedAt = T0 };
            await h.Sessions.SaveConflictsAsync([c], ct);
            Assert.Equal(choice, (await h.Sessions.GetConflictAsync(c.ConflictId, ct))!.Choice);
        }
    }

    [Fact]
    public async Task Pending_writes_are_replaced_whole_and_keep_their_applied_flag()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        var session = Session(null);
        await h.Sessions.SaveSessionAsync(session, ct);
        await h.Sessions.SavePendingAsync(session.SessionId, [new PendingWrite("kanban_task", "t-1", new Dictionary<string, string?> { ["title"] = "A" })], ct);

        await h.Sessions.SavePendingAsync(
            session.SessionId,
            [
                new PendingWrite("kanban_task", "t-2", new Dictionary<string, string?> { ["due"] = null, ["title"] = "B" }, Applied: true),
                new PendingWrite("kanban_task", "t-1", new Dictionary<string, string?> { ["title"] = "A2" }),
            ],
            ct);

        var read = (await h.Sessions.ListPendingAsync(session.SessionId, ct)).OrderBy(p => p.TargetId, StringComparer.Ordinal).ToList();
        Assert.Equal(["t-1", "t-2"], read.Select(p => p.TargetId));
        Assert.False(read[0].Applied);
        Assert.Equal("A2", read[0].Fields["title"]);
        Assert.True(read[1].Applied);
        Assert.Null(read[1].Fields["due"]);
        Assert.Empty(await h.Sessions.ListPendingAsync(Guid.NewGuid(), ct));
    }
}

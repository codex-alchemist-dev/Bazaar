using Bazaar.Server.Reimport;
using Cdax.Core;

namespace Bazaar.Server.ArchiveSync.Tests;

/// <summary>The three-way planner and the object runner (doc 76 section 9.3 items 1, 4, 6, 7).</summary>
public sealed class PlannerAndRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static ArchiveObject O(string key, string sha) => new(key, sha, 1);

    private static ManifestEntry M(string key, string sha, int daysAgo = 1) => new("t", key, sha, _now.AddDays(-daysAgo));

    private static IReadOnlyList<PlannedAction> Plan(
        ArchiveObject[] local, ManifestEntry[] baseline, ArchiveObject[] remote, TestSettings? settings = null) =>
        ArchiveSyncPlanner.Plan("t", local, baseline, remote, settings ?? new TestSettings(), _now).Actions;

    [Fact]
    public void Missing_remotely_is_uploaded()
    {
        var a = Assert.Single(Plan([O("k", "h1")], [], []));
        Assert.Equal(SyncActionKind.Upload, a.Kind);
    }

    [Fact]
    public void Present_and_equal_needs_nothing()
    {
        Assert.Empty(Plan([O("k", "h1")], [M("k", "h1")], [O("k", "h1")]));
    }

    [Fact]
    public void Remote_unchanged_against_base_while_local_changed_is_uploaded_not_flagged()
    {
        var a = Assert.Single(Plan([O("k", "h2")], [M("k", "h1")], [O("k", "h1")]));
        Assert.Equal(SyncActionKind.Upload, a.Kind);
    }

    [Fact]
    public void Changed_remotely_is_flagged_drift_and_never_uploaded_over()
    {
        var a = Assert.Single(Plan([O("k", "h1")], [M("k", "h1")], [O("k", "tampered")]));
        Assert.Equal(SyncActionKind.FlagDrift, a.Kind);
        Assert.Equal(("h1", "h1", "tampered"), (a.Base, a.Local, a.Remote));
    }

    [Fact]
    public void A_remote_object_with_no_base_that_differs_from_local_is_drift_too()
    {
        Assert.Equal(SyncActionKind.FlagDrift, Assert.Single(Plan([O("k", "h1")], [], [O("k", "other")])).Kind);
    }

    [Fact]
    public void Drift_policy_ignore_says_nothing()
    {
        Assert.Empty(Plan([O("k", "h1")], [M("k", "h1")], [O("k", "tampered")], new TestSettings { DriftPolicy = DriftPolicy.Ignore }));
    }

    [Fact]
    public void An_extra_remote_object_the_sync_never_wrote_is_left_alone_and_reported()
    {
        var a = Assert.Single(Plan([], [], [O("extra", "h")], new TestSettings { MirrorDeletions = true }));
        Assert.Equal(SyncActionKind.ReportExtra, a.Kind);
    }

    [Fact]
    public void A_pruned_object_is_deleted_remotely_only_with_mirror_deletions_and_only_if_the_sync_wrote_it()
    {
        var off = Plan([], [M("k", "h1")], [O("k", "h1")]);
        Assert.Empty(off);

        var on = Plan([], [M("k", "h1")], [O("k", "h1")], new TestSettings { MirrorDeletions = true });
        Assert.Equal(SyncActionKind.Delete, Assert.Single(on).Kind);
    }

    [Fact]
    public void A_pruned_object_that_changed_remotely_is_flagged_never_deleted()
    {
        var a = Assert.Single(Plan([], [M("k", "h1")], [O("k", "changed")], new TestSettings { MirrorDeletions = true }));
        Assert.Equal(SyncActionKind.FlagDrift, a.Kind);
    }

    [Fact]
    public void With_mirroring_off_a_pruned_copy_kept_past_the_erasure_window_is_reported_not_deleted()
    {
        var settings = new TestSettings { ErasureWindow = TimeSpan.FromDays(30) };
        Assert.Empty(Plan([], [M("k", "h1", daysAgo: 29)], [O("k", "h1")], settings));
        var late = Assert.Single(Plan([], [M("k", "h1", daysAgo: 31)], [O("k", "h1")], settings));
        Assert.Equal(SyncActionKind.ReportRetentionBeyondWindow, late.Kind);
    }

    [Fact]
    public void Planner_never_plans_a_delete_for_an_object_still_held_locally_or_not_in_the_manifest()
    {
        var settings = new TestSettings { MirrorDeletions = true };
        var actions = Plan([O("kept", "h")], [M("kept", "h"), M("gone", "g")], [O("kept", "h"), O("gone", "g"), O("foreign", "f")], settings);
        Assert.Equal(["gone"], actions.Where(a => a.Kind == SyncActionKind.Delete).Select(a => a.ObjectKey));
        Assert.DoesNotContain(actions, a => a.Kind == SyncActionKind.Delete && a.ObjectKey is "kept" or "foreign");
    }

    [Fact]
    public void External_names_carry_the_date_and_a_short_content_hash()
    {
        var name = ArchiveNaming.ExternalName("vault/notes.tar.zst", _now, "ABCDEF0123456789");
        Assert.Equal("vault_notes.tar-20261201-abcdef01.zst", name);
        Assert.NotEqual(name, ArchiveNaming.ExternalName("vault/notes.tar.zst", _now, "0123456789ABCDEF"));
        Assert.Equal("plain-20261201-abcdef01", ArchiveNaming.ExternalName("plain", _now, "abcdef0123"));
        Assert.Throws<ArgumentException>(() => ArchiveNaming.ExternalName("x", _now, "abc"));
    }

    // ---- runner -------------------------------------------------------------------------------------

    private sealed class Rig
    {
        public InMemoryArchiveTargetStore Targets { get; } = new();

        public InMemorySyncCursorStore Cursors { get; } = new();

        public InMemoryArchiveManifestStore Manifests { get; } = new();

        public RecordingAuditLog Audit { get; } = new();

        public TestSettings Settings { get; } = new();

        public FixedTime Time { get; } = new(_now);

        public RecordingSessionStore Sessions { get; } = new();

        public async Task<ArchiveObjectSyncRunner> BuildAsync(string target = "t") =>
            await BuildAsync(target, new ReimportDriftConflictSink(Sessions, Time));

        public async Task<ArchiveObjectSyncRunner> BuildAsync(string target, IArchiveConflictSink sink)
        {
            await Targets.SaveAsync(new ArchiveTargetState(target, "custom", true), TestContext.Current.CancellationToken);
            return new ArchiveObjectSyncRunner(Targets, Cursors, Manifests, Settings, Audit, sink, Time);
        }
    }

    private static LocalArchiveObject L(string key, string sha) => new(O(key, sha), "/tmp/" + key);

    internal sealed class RecordingSessionStore : IReimportSessionStore
    {
        public List<ReimportSession> Sessions { get; } = [];

        public List<ReimportConflict> Conflicts { get; } = [];

        public ValueTask SaveSessionAsync(ReimportSession session, CancellationToken ct)
        {
            Sessions.Add(session);
            return ValueTask.CompletedTask;
        }

        public ValueTask SaveConflictsAsync(IReadOnlyList<ReimportConflict> conflicts, CancellationToken ct)
        {
            Conflicts.AddRange(conflicts);
            return ValueTask.CompletedTask;
        }

        public ValueTask<ReimportSession?> GetSessionAsync(Guid sessionId, CancellationToken ct) => ValueTask.FromResult<ReimportSession?>(null);

        public ValueTask<IReadOnlyList<ReimportSession>> ListOpenAsync(Cdax.Core.Principal submittedBy, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<ReimportSession>>([]);

        public ValueTask<IReadOnlyList<ReimportConflict>> ListConflictsAsync(Guid sessionId, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<ReimportConflict>>([]);

        public ValueTask<ReimportConflict?> GetConflictAsync(Guid conflictId, CancellationToken ct) => ValueTask.FromResult<ReimportConflict?>(null);

        public ValueTask SavePendingAsync(Guid sessionId, IReadOnlyList<PendingWrite> pending, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<IReadOnlyList<PendingWrite>> ListPendingAsync(Guid sessionId, CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<PendingWrite>>([]);
    }

    [Fact]
    public async Task The_runner_uploads_and_advances_the_manifest_and_cursor_after_each_confirmation()
    {
        var rig = new Rig();
        var runner = await rig.BuildAsync();
        var child = new FakeChild("t");

        var result = await runner.RunAsync(child, [L("a", "h1"), L("b", "h2")], Ct);

        Assert.Equal(2, result.Uploaded);
        Assert.Equal(["a", "b"], (await rig.Manifests.ListAsync("t", Ct)).Select(e => e.ObjectKey));
        Assert.Equal("b", (await rig.Cursors.GetAsync("t", "blobs", Ct))!.LastItem);
    }

    [Fact]
    public async Task A_crash_mid_run_resumes_without_re_uploading_or_skipping()
    {
        var rig = new Rig();
        var runner = await rig.BuildAsync();
        var child = new FakeChild("t") { FailObjectPutAfter = 1 };
        var local = new[] { L("a", "h1"), L("b", "h2"), L("c", "h3") };

        await Assert.ThrowsAsync<IOException>(() => runner.RunAsync(child, local, Ct));
        Assert.Equal(["a"], (await rig.Manifests.ListAsync("t", Ct)).Select(e => e.ObjectKey));

        child.FailObjectPutAfter = null;
        child.PutKeys.Clear();
        var second = await runner.RunAsync(child, local, Ct);

        Assert.Equal(["b", "c"], child.PutKeys);
        Assert.Equal(2, second.Uploaded);
        Assert.Equal(3, child.Objects.Count);
    }

    [Fact]
    public async Task Drift_is_flagged_audited_and_handed_to_the_reimport_decision_store_never_overwritten()
    {
        var rig = new Rig();
        var runner = await rig.BuildAsync();
        await rig.Manifests.UpsertAsync(new ManifestEntry("t", "k", "h1", _now.AddDays(-1)), Ct);
        var child = new FakeChild("t");
        child.Objects["k"] = "tampered";

        var result = await runner.RunAsync(child, [L("k", "h1")], Ct);

        Assert.Equal(1, result.Drifted);
        Assert.Empty(child.PutKeys);
        Assert.Equal("tampered", child.Objects["k"]);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == ArchiveSyncAuditKinds.DriftFlagged && e.Actor == "service:archive-sync");
        var session = Assert.Single(rig.Sessions.Sessions);
        Assert.Equal(ReimportSessionState.AwaitingReview, session.State);
        var conflict = Assert.Single(rig.Sessions.Conflicts);
        Assert.Equal(session.SessionId, conflict.SessionId);
        Assert.Equal(("archive_object", "t/k", "sha256", "h1", "h1", "tampered"), (conflict.TargetKind, conflict.TargetId, conflict.Field, conflict.Base, conflict.Ours, conflict.Theirs));
    }

    [Fact]
    public async Task Mirror_deletions_removes_only_manifest_known_objects()
    {
        var rig = new Rig();
        rig.Settings.MirrorDeletions = true;
        var runner = await rig.BuildAsync();
        await rig.Manifests.UpsertAsync(new ManifestEntry("t", "old", "h", _now.AddDays(-1)), Ct);
        var child = new FakeChild("t");
        child.Objects["old"] = "h";
        child.Objects["foreign"] = "f";

        var result = await runner.RunAsync(child, [], Ct);

        Assert.Equal(1, result.Deleted);
        Assert.Equal(["old"], child.DeletedKeys);
        Assert.True(child.Objects.ContainsKey("foreign"));
        Assert.Empty(await rig.Manifests.ListAsync("t", Ct));
    }

    [Fact]
    public async Task A_child_that_goes_unreachable_mid_run_is_paused_and_the_run_returns()
    {
        var rig = new Rig();
        var runner = await rig.BuildAsync();
        var child = new FakeChild("t") { FailList = new ArchiveTargetUnreachableException("bucket deleted") };
        var result = await runner.RunAsync(child, [L("a", "h")], Ct);
        Assert.True(result.Skipped);
        Assert.Equal("bucket deleted", (await rig.Targets.GetAsync("t", Ct))!.PausedReason);
    }

    [Fact]
    public async Task A_paused_child_is_skipped_by_the_runner()
    {
        var rig = new Rig();
        var runner = await rig.BuildAsync();
        await rig.Targets.PauseAsync("t", "operator hold", Ct);
        var child = new FakeChild("t");
        var result = await runner.RunAsync(child, [L("a", "h")], Ct);
        Assert.True(result.Skipped);
        Assert.Empty(child.PutKeys);
    }

    [Fact]
    public async Task The_manifest_is_the_base_a_remote_that_matches_it_is_not_drift()
    {
        var rig = new Rig();
        var runner = await rig.BuildAsync();
        var child = new FakeChild("t");
        await runner.RunAsync(child, [L("a", "h1")], Ct);
        var again = await runner.RunAsync(child, [L("a", "h1")], Ct);
        Assert.Equal(0, again.Uploaded);
        Assert.Equal(0, again.Drifted);
    }

    [Fact]
    public async Task The_cursor_never_moves_back_in_time()
    {
        var store = new InMemorySyncCursorStore();
        await store.AdvanceAsync(new SyncCursor("t", "s", "b", _now), Ct);
        await store.AdvanceAsync(new SyncCursor("t", "s", "a", _now.AddDays(-1)), Ct);
        Assert.Equal("b", (await store.GetAsync("t", "s", Ct))!.LastItem);
        _ = Principal.System("x");
    }
}

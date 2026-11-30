using Cdax.Core;

namespace Bazaar.Server.ArchiveSync.Tests;

/// <summary>The composite offsite target (doc 76 section 9.2 and 9.3, section 14 "ArchiveSync").</summary>
public sealed class CompositeBackupTargetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Rig
    {
        public InMemoryArchiveTargetStore Targets { get; } = new();

        public InMemorySyncCursorStore Cursors { get; } = new();

        public InMemoryArchiveSnapshotMap Map { get; } = new();

        public RecordingAuditLog Audit { get; } = new();

        public TestSettings Settings { get; } = new();

        public FixedTime Time { get; } = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

        public CompositeBackupTarget Build(params IArchiveSyncTarget[] children) =>
            new(children, Targets, Cursors, Map, Settings, Audit, Time);
    }

    [Fact]
    public async Task The_composite_is_one_backup_target_named_composite_and_fans_out_to_every_child()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b");
        var composite = rig.Build(a, b);
        Assert.IsAssignableFrom<Cdax.Backup.IBackupTarget>(composite);
        Assert.Equal("composite", composite.Name);

        var snap = await composite.PutDirectoryAsync("/tmp/x", ["stream:base"], Ct);

        Assert.Single(a.Snapshots);
        Assert.Single(b.Snapshots);
        var map = await rig.Map.ListAsync(Ct);
        Assert.Equal(["a", "b"], map[snap.SnapshotId].Keys.Order(StringComparer.Ordinal));
        Assert.Equal("a-snap-1", map[snap.SnapshotId]["a"]);
    }

    [Fact]
    public async Task Each_cursor_advances_only_for_the_child_that_confirmed()
    {
        var rig = new Rig();
        FakeChild ok = new("ok"), bad = new("bad") { FailPut = new IOException("boom") };
        var composite = rig.Build(ok, bad);

        await composite.PutDirectoryAsync("/tmp/x", ["stream:wal"], Ct);

        Assert.Equal("ok-snap-1", (await rig.Cursors.GetAsync("ok", "wal", Ct))!.LastItem);
        Assert.Null(await rig.Cursors.GetAsync("bad", "wal", Ct));
    }

    [Fact]
    public async Task A_failed_child_catches_up_on_the_next_run_without_the_others_being_skipped()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b") { FailPut = new IOException("down") };
        var composite = rig.Build(a, b);
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        Assert.Null(await rig.Cursors.GetAsync("b", "base", Ct));

        b.FailPut = null; // the crashed or failed child is back
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);

        Assert.Equal("b-snap-1", (await rig.Cursors.GetAsync("b", "base", Ct))!.LastItem);
        Assert.Equal("a-snap-2", (await rig.Cursors.GetAsync("a", "base", Ct))!.LastItem);
    }

    [Fact]
    public async Task One_failing_child_with_min_targets_ok_met_is_amber_not_a_failure()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b") { FailPut = new IOException("down") };
        var composite = rig.Build(a, b);

        var snap = await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        var status = await composite.AssessAsync(Ct);

        Assert.NotNull(snap);
        Assert.Equal(SyncHealthLevel.Amber, status.Level);
        Assert.Equal(["a"], status.Holders);
        Assert.Equal(["b"], status.Lagging);
    }

    [Fact]
    public async Task Fewer_than_min_targets_ok_throws_and_status_is_red()
    {
        var rig = new Rig();
        rig.Settings.MinTargetsOk = 2;
        FakeChild a = new("a"), b = new("b") { FailPut = new IOException("down") };
        var composite = rig.Build(a, b);

        var ex = await Assert.ThrowsAsync<ArchiveSyncException>(() => composite.PutDirectoryAsync("/tmp/x", [], Ct));
        Assert.Contains("b", ex.Message, StringComparison.Ordinal);
        Assert.Empty(await rig.Map.ListAsync(Ct));
    }

    [Fact]
    public async Task Status_is_red_when_fewer_than_min_targets_ok_hold_the_newest_snapshot()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b");
        var composite = rig.Build(a, b);
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        rig.Settings.MinTargetsOk = 2;
        b.FailPut = new IOException("down");
        a.FailPut = new IOException("down");
        // Newest snapshot now exists only on a and b from run one. Make a lose it, as if pruned externally.
        a.Snapshots.Clear();

        var status = await composite.AssessAsync(Ct);
        Assert.Equal(SyncHealthLevel.Red, status.Level);
    }

    [Fact]
    public async Task Status_is_green_when_every_active_child_holds_the_newest_snapshot()
    {
        var rig = new Rig();
        var composite = rig.Build(new FakeChild("a"), new FakeChild("b"));
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        var status = await composite.AssessAsync(Ct);
        Assert.Equal(SyncHealthLevel.Green, status.Level);
        Assert.Empty(status.Lagging);
    }

    [Fact]
    public async Task An_unreachable_child_is_paused_with_a_reason_audited_and_not_resumed_automatically()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b") { FailPut = new ArchiveTargetUnreachableException("access key revoked") };
        var composite = rig.Build(a, b);

        await composite.PutDirectoryAsync("/tmp/x", [], Ct);

        var state = await rig.Targets.GetAsync("b", Ct);
        Assert.Equal("access key revoked", state!.PausedReason);
        Assert.Contains(rig.Audit.Entries, e => e.Kind == ArchiveSyncAuditKinds.TargetPaused && e.Payload.Contains("access key revoked", StringComparison.Ordinal));

        // The child is healthy again, but a paused child is skipped: nothing resumes it by itself.
        b.FailPut = null;
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        Assert.Empty(b.Snapshots);
        Assert.NotNull((await rig.Targets.GetAsync("b", Ct))!.PausedReason);
    }

    [Fact]
    public async Task Only_an_explicit_attributed_operator_action_resumes_a_child()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b") { FailPut = new ArchiveTargetUnreachableException("drive unmounted") };
        var composite = rig.Build(a, b);
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        b.FailPut = null;

        var control = new ArchiveSyncControl(rig.Targets, rig.Audit, rig.Time);
        await control.ResumeAsync("b", Principal.User("owner"), Ct);
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);

        Assert.Single(b.Snapshots);
        var resumed = Assert.Single(rig.Audit.Entries, e => e.Kind == ArchiveSyncAuditKinds.TargetResumed);
        Assert.Equal("user:owner", resumed.Actor);
    }

    [Fact]
    public async Task With_every_child_paused_the_run_fails_closed()
    {
        var rig = new Rig();
        var composite = rig.Build(new FakeChild("a") { FailPut = new ArchiveTargetUnreachableException("gone") });
        await Assert.ThrowsAsync<ArchiveSyncException>(() => composite.PutDirectoryAsync("/tmp/x", [], Ct));
        await Assert.ThrowsAsync<ArchiveSyncException>(() => composite.PutDirectoryAsync("/tmp/x", [], Ct));
    }

    [Fact]
    public async Task Uploads_run_in_parallel_up_to_max_parallel_targets()
    {
        var rig = new Rig();
        rig.Settings.MaxParallelTargets = 2;
        var gauge = new Gauge();
        var children = Enumerable.Range(0, 5).Select(i => new FakeChild("c" + i, gauge: gauge) { Delay = TimeSpan.FromMilliseconds(40) }).ToArray();
        var composite = rig.Build(children);

        await composite.PutDirectoryAsync("/tmp/x", [], Ct);

        Assert.All(children, c => Assert.Single(c.Snapshots));
        Assert.InRange(gauge.Peak, 2, 2); // parallel, and never more than the limit
    }

    [Fact]
    public async Task List_unions_by_snapshot_id_newest_first_with_per_child_presence()
    {
        var rig = new Rig();
        FakeChild a = new("a"), b = new("b");
        var composite = rig.Build(a, b);
        var first = await composite.PutDirectoryAsync("/tmp/x", ["t1"], Ct);
        b.FailPut = new IOException("down");
        var second = await composite.PutDirectoryAsync("/tmp/x", ["t2"], Ct);

        var list = await composite.ListWithPresenceAsync(Ct);

        Assert.Equal([second.SnapshotId, first.SnapshotId], list.Select(i => i.Snapshot.SnapshotId));
        Assert.Equal(["a"], list[0].PerTarget.Keys);
        Assert.Equal(["a", "b"], list[1].PerTarget.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(2, (await composite.ListAsync(Ct)).Count);
    }

    [Fact]
    public async Task Snapshots_a_child_holds_that_the_composite_did_not_make_appear_under_their_own_id()
    {
        var rig = new Rig();
        var a = new FakeChild("a");
        a.Snapshots.Add(new ChildSnapshot("old-1", DateTimeOffset.UnixEpoch, ["legacy"]));
        var composite = rig.Build(a);
        Assert.Equal("old-1", Assert.Single(await composite.ListAsync(Ct)).SnapshotId);
    }

    [Fact]
    public async Task A_child_found_unreachable_while_listing_is_paused()
    {
        var rig = new Rig();
        var a = new FakeChild("a") { FailList = new ArchiveTargetUnreachableException("revoked") };
        var composite = rig.Build(a, new FakeChild("b"));
        _ = await composite.ListAsync(Ct);
        Assert.Equal("revoked", (await rig.Targets.GetAsync("a", Ct))!.PausedReason);
    }

    [Fact]
    public async Task Every_audit_entry_names_a_principal_and_the_fanout_is_recorded_per_child()
    {
        var rig = new Rig();
        var composite = rig.Build(new FakeChild("a"), new FakeChild("b") { FailPut = new IOException("x") });
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);

        Assert.All(rig.Audit.Entries, e => Assert.True(Principal.TryParse(e.Actor, out _), e.Actor));
        Assert.Equal(2, rig.Audit.Entries.Count(e => e.Kind == ArchiveSyncAuditKinds.SnapshotFanout));
        Assert.Contains(rig.Audit.Entries, e => e.Kind == ArchiveSyncAuditKinds.TargetAdded);
    }

    [Fact]
    public async Task A_child_error_message_never_reaches_the_audit_log()
    {
        var rig = new Rig();
        var composite = rig.Build(new FakeChild("a"), new FakeChild("b") { FailPut = new IOException("/secret/path/key=abc123") });
        await composite.PutDirectoryAsync("/tmp/x", [], Ct);
        Assert.DoesNotContain(rig.Audit.Entries, e => e.Payload.Contains("abc123", StringComparison.Ordinal));
    }
}

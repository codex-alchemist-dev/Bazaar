using Cdax.Core;

namespace Bazaar.Server.ArchiveSync.Postgres.Tests;

/// <summary>The four stores under test and whatever backs them. Disposing the handle drops the backing state.</summary>
public sealed class StoreHandle(
    IArchiveTargetStore targets, ISyncCursorStore cursors, IArchiveManifestStore manifests, IArchiveSnapshotMap snapshots, Func<ValueTask> dispose) : IAsyncDisposable
{
    public IArchiveTargetStore Targets { get; } = targets;

    public ISyncCursorStore Cursors { get; } = cursors;

    public IArchiveManifestStore Manifests { get; } = manifests;

    public IArchiveSnapshotMap Snapshots { get; } = snapshots;

    public ValueTask DisposeAsync() => dispose();
}

/// <summary>
/// The behaviour every archive sync store must show (doc 76 section 9.4). The in-memory stores and the Postgres stores both run these
/// tests, so the two cannot drift apart.
/// </summary>
public abstract class ArchiveStoreContract
{
    protected static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    protected static readonly Principal Operator = Principal.User("owner");

    protected abstract Task<StoreHandle> OpenAsync(CancellationToken ct);

    [Fact]
    public async Task A_target_round_trips_and_lists_in_id_order()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "restic-b2", true, null, T0), ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("s3", "restic-s3", false), ct);

        var listed = await h.Targets.ListAsync(ct);

        Assert.Equal(["b2", "s3"], listed.Select(t => t.TargetId));
        var b2 = await h.Targets.GetAsync("b2", ct);
        Assert.Equal(("restic-b2", true, null, T0), (b2!.Kind, b2.Enabled, b2.PausedReason, b2.LastOkAt));
        Assert.True(b2.Active);
        var s3 = await h.Targets.GetAsync("s3", ct);
        Assert.False(s3!.Enabled);
        Assert.False(s3.Active);
        Assert.Null(s3.LastOkAt);
        Assert.Null(await h.Targets.GetAsync("missing", ct));
    }

    [Fact]
    public async Task Saving_a_target_again_replaces_the_row()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "restic-b2", true), ct);

        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "custom", false, "operator", T0), ct);

        var read = await h.Targets.GetAsync("b2", ct);
        Assert.Equal(("custom", false, "operator", T0), (read!.Kind, read.Enabled, read.PausedReason, read.LastOkAt));
        Assert.Single(await h.Targets.ListAsync(ct));
    }

    [Fact]
    public async Task A_pause_stays_until_an_operator_resumes_and_a_pause_of_an_unknown_target_is_a_no_op()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "restic-b2", true), ct);

        await h.Targets.PauseAsync("b2", "key revoked", ct);
        await h.Targets.PauseAsync("ghost", "nothing", ct);

        var paused = await h.Targets.GetAsync("b2", ct);
        Assert.Equal("key revoked", paused!.PausedReason);
        Assert.False(paused.Active);
        Assert.Null(await h.Targets.GetAsync("ghost", ct));

        await h.Targets.ResumeAsync("b2", Operator, ct);

        Assert.True((await h.Targets.GetAsync("b2", ct))!.Active);
    }

    [Fact]
    public async Task Resuming_needs_an_operator_principal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await h.Targets.ResumeAsync("b2", null!, ct));
    }

    [Fact]
    public async Task A_cursor_advances_and_never_moves_back_in_time()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "restic-b2", true), ct);
        Assert.Null(await h.Cursors.GetAsync("b2", "wal", ct));

        await h.Cursors.AdvanceAsync(new SyncCursor("b2", "wal", "000002", T0.AddHours(2)), ct);
        await h.Cursors.AdvanceAsync(new SyncCursor("b2", "wal", "000001", T0.AddHours(1)), ct);

        var cursor = await h.Cursors.GetAsync("b2", "wal", ct);
        Assert.Equal(("000002", T0.AddHours(2)), (cursor!.LastItem, cursor.ConfirmedAt));

        await h.Cursors.AdvanceAsync(new SyncCursor("b2", "wal", "000003", T0.AddHours(3)), ct);

        Assert.Equal("000003", (await h.Cursors.GetAsync("b2", "wal", ct))!.LastItem);
    }

    [Fact]
    public async Task Cursors_are_kept_per_target_and_stream()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "restic-b2", true), ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("s3", "restic-s3", true), ct);

        await h.Cursors.AdvanceAsync(new SyncCursor("b2", "wal", "w", T0), ct);
        await h.Cursors.AdvanceAsync(new SyncCursor("b2", "base", "b", T0), ct);
        await h.Cursors.AdvanceAsync(new SyncCursor("s3", "wal", "other", T0), ct);

        Assert.Equal("w", (await h.Cursors.GetAsync("b2", "wal", ct))!.LastItem);
        Assert.Equal("b", (await h.Cursors.GetAsync("b2", "base", ct))!.LastItem);
        Assert.Equal("other", (await h.Cursors.GetAsync("s3", "wal", ct))!.LastItem);
        Assert.Null(await h.Cursors.GetAsync("s3", "blobs", ct));
    }

    [Fact]
    public async Task The_manifest_upserts_lists_per_target_in_key_order_and_removes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("b2", "restic-b2", true), ct);
        await h.Targets.SaveAsync(new ArchiveTargetState("s3", "restic-s3", true), ct);
        await h.Manifests.UpsertAsync(new ManifestEntry("b2", "data/b", "aa", T0), ct);
        await h.Manifests.UpsertAsync(new ManifestEntry("b2", "data/a", "bb", T0), ct);
        await h.Manifests.UpsertAsync(new ManifestEntry("s3", "data/a", "cc", T0), ct);

        await h.Manifests.UpsertAsync(new ManifestEntry("b2", "data/b", "dd", T0.AddHours(1)), ct);

        var b2 = await h.Manifests.ListAsync("b2", ct);
        Assert.Equal(["data/a", "data/b"], b2.Select(e => e.ObjectKey));
        Assert.Equal(("dd", T0.AddHours(1)), (b2[1].Sha256, b2[1].ConfirmedAt));
        Assert.Equal("cc", Assert.Single(await h.Manifests.ListAsync("s3", ct)).Sha256);

        await h.Manifests.RemoveAsync("b2", "data/a", ct);
        await h.Manifests.RemoveAsync("b2", "never-existed", ct);

        Assert.Equal(["data/b"], (await h.Manifests.ListAsync("b2", ct)).Select(e => e.ObjectKey));
        Assert.Single(await h.Manifests.ListAsync("s3", ct));
        Assert.Empty(await h.Manifests.ListAsync("unknown", ct));
    }

    [Fact]
    public async Task A_composite_snapshot_maps_to_each_childs_snapshot_and_a_put_replaces()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await OpenAsync(ct);
        Assert.Empty(await h.Snapshots.ListAsync(ct));
        await h.Snapshots.PutAsync("snap-1", new Dictionary<string, string> { ["b2"] = "b2-9", ["s3"] = "s3-4" }, ct);
        await h.Snapshots.PutAsync("snap-2", new Dictionary<string, string> { ["b2"] = "b2-10" }, ct);

        await h.Snapshots.PutAsync("snap-2", new Dictionary<string, string> { ["b2"] = "b2-11", ["s3"] = "s3-5" }, ct);

        var all = await h.Snapshots.ListAsync(ct);
        Assert.Equal(["snap-1", "snap-2"], all.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("b2-9", "s3-4"), (all["snap-1"]["b2"], all["snap-1"]["s3"]));
        Assert.Equal(("b2-11", "s3-5"), (all["snap-2"]["b2"], all["snap-2"]["s3"]));
    }
}

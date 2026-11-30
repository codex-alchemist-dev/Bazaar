using Cdax.Core;

namespace Bazaar.Server.ArchiveSync;

/// <summary>A snapshot one child holds.</summary>
public sealed record ChildSnapshot(string SnapshotId, DateTimeOffset TakenAt, IReadOnlyList<string> Tags);

/// <summary>
/// Thrown by a child when it is unreachable or has lost access (revoked key, unmounted drive, deleted bucket). The composite pauses the
/// child with this message as the reason and never resumes it by itself (doc 76 section 9.3 item 3).
/// </summary>
public sealed class ArchiveTargetUnreachableException : Exception
{
    /// <summary>Creates the exception with the reason shown to the operator.</summary>
    public ArchiveTargetUnreachableException(string reason)
        : base(reason)
    {
    }

    /// <summary>Creates the exception with the reason and the failure behind it.</summary>
    public ArchiveTargetUnreachableException(string reason, Exception inner)
        : base(reason, inner)
    {
    }

    /// <summary>Creates an empty exception.</summary>
    public ArchiveTargetUnreachableException()
    {
    }
}

/// <summary>One offsite child of the composite (doc 76 section 9.2). A restic target, a directory or a custom target adapts to this.</summary>
public interface IArchiveSyncTarget
{
    /// <summary>The operator-chosen id of the child (<c>archive_sync_target.target_id</c>).</summary>
    string TargetId { get; }

    /// <summary>The kind, for example <c>restic-s3</c>, <c>restic-b2</c> or <c>custom</c>.</summary>
    string Kind { get; }

    /// <summary>Uploads a directory as one snapshot and returns the child's own snapshot. Returns only after the child confirms.</summary>
    Task<ChildSnapshot> PutDirectoryAsync(string localDirectory, IReadOnlyList<string> tags, CancellationToken ct);

    /// <summary>Lists the child's snapshots, newest first.</summary>
    Task<IReadOnlyList<ChildSnapshot>> ListAsync(CancellationToken ct);
}

/// <summary>One object as the planner sees it: its key (an external name), content hash and size.</summary>
public sealed record ArchiveObject(string Key, string Sha256, long Bytes);

/// <summary>A local object to upload: the object plus where its bytes are.</summary>
public sealed record LocalArchiveObject(ArchiveObject Item, string LocalPath);

/// <summary>Optional object-level capability of a child, needed for three-way drift reconciliation (doc 76 section 9.3 item 4).</summary>
public interface IArchiveObjectTarget : IArchiveSyncTarget
{
    /// <summary>Lists the objects the child holds.</summary>
    Task<IReadOnlyList<ArchiveObject>> ListObjectsAsync(CancellationToken ct);

    /// <summary>Uploads one object. Returns only after the child confirms it.</summary>
    Task PutObjectAsync(LocalArchiveObject local, CancellationToken ct);

    /// <summary>Deletes one object. Only called for an object the sync itself uploaded, and only when <c>archive_sync.mirror_deletions</c> is on.</summary>
    Task DeleteObjectAsync(string key, CancellationToken ct);
}

/// <summary>The operator-managed state of one child (<c>archive_sync_target</c>).</summary>
public sealed record ArchiveTargetState(string TargetId, string Kind, bool Enabled, string? PausedReason = null, DateTimeOffset? LastOkAt = null)
{
    /// <summary>True when the child takes part in fan-out: enabled and not paused.</summary>
    public bool Active => Enabled && PausedReason is null;
}

/// <summary>Stores child state. A pause is cleared only by <see cref="ResumeAsync"/>, which needs an operator <see cref="Principal"/>.</summary>
public interface IArchiveTargetStore
{
    /// <summary>All children.</summary>
    ValueTask<IReadOnlyList<ArchiveTargetState>> ListAsync(CancellationToken ct);

    /// <summary>One child, or null.</summary>
    ValueTask<ArchiveTargetState?> GetAsync(string targetId, CancellationToken ct);

    /// <summary>Inserts a child or replaces its row.</summary>
    ValueTask SaveAsync(ArchiveTargetState state, CancellationToken ct);

    /// <summary>Pauses a child with a reason. Idempotent.</summary>
    ValueTask PauseAsync(string targetId, string reason, CancellationToken ct);

    /// <summary>Clears a pause. Only an explicit operator action calls this; the sync never does.</summary>
    ValueTask ResumeAsync(string targetId, Principal operatorPrincipal, CancellationToken ct);
}

/// <summary>A per-target, per-stream cursor (<c>archive_sync_cursor</c>), advanced only after the child confirms.</summary>
public sealed record SyncCursor(string TargetId, string Stream, string LastItem, DateTimeOffset ConfirmedAt);

/// <summary>Stores cursors.</summary>
public interface ISyncCursorStore
{
    /// <summary>The cursor of a target and stream, or null.</summary>
    ValueTask<SyncCursor?> GetAsync(string targetId, string stream, CancellationToken ct);

    /// <summary>Advances a cursor after a confirmation. A cursor never moves back in time.</summary>
    ValueTask AdvanceAsync(SyncCursor cursor, CancellationToken ct);
}

/// <summary>One confirmed object of a child (<c>archive_sync_manifest</c>): the base of the three-way sync.</summary>
public sealed record ManifestEntry(string TargetId, string ObjectKey, string Sha256, DateTimeOffset ConfirmedAt);

/// <summary>Stores each child's last confirmed manifest locally.</summary>
public interface IArchiveManifestStore
{
    /// <summary>The confirmed manifest of a child.</summary>
    ValueTask<IReadOnlyList<ManifestEntry>> ListAsync(string targetId, CancellationToken ct);

    /// <summary>Records an object as confirmed.</summary>
    ValueTask UpsertAsync(ManifestEntry entry, CancellationToken ct);

    /// <summary>Forgets an object after its mirrored deletion.</summary>
    ValueTask RemoveAsync(string targetId, string objectKey, CancellationToken ct);
}

/// <summary>Maps a composite snapshot id to each child's own snapshot id (<c>archive_sync_snapshot</c>).</summary>
public interface IArchiveSnapshotMap
{
    /// <summary>Records the mapping.</summary>
    ValueTask PutAsync(string snapshotId, IReadOnlyDictionary<string, string> perTarget, CancellationToken ct);

    /// <summary>All mappings.</summary>
    ValueTask<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ListAsync(CancellationToken ct);
}

/// <summary>The sync settings the composite and planner read (doc 76 section 9.5). Read per call so a change applies at once.</summary>
public interface IArchiveSyncSettings
{
    /// <summary>At least this many children must confirm for a fan-out to succeed.</summary>
    int MinTargetsOk { get; }

    /// <summary>How many children upload at the same time.</summary>
    int MaxParallelTargets { get; }

    /// <summary>Whether deletions of pruned local objects are mirrored to children.</summary>
    bool MirrorDeletions { get; }

    /// <summary>What to do with an object that changed on a child.</summary>
    DriftPolicy DriftPolicy { get; }

    /// <summary>The erasure window (<c>erasure.backup_window_days</c>, doc 33 Conflict 8): no offsite copy may outlive it once the local copy is gone.</summary>
    TimeSpan ErasureWindow { get; }
}

/// <summary>What the planner does with an object changed on a child (<c>archive_sync.drift_policy</c>).</summary>
public enum DriftPolicy
{
    /// <summary>Flag it as a conflict for a human. Nothing is overwritten.</summary>
    Flag,

    /// <summary>Do nothing and say nothing.</summary>
    Ignore,
}

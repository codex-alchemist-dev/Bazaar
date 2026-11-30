namespace Bazaar.Server.ArchiveSync;

/// <summary>What the planner decided for one object of one child.</summary>
public enum SyncActionKind
{
    /// <summary>Missing remotely or newer locally: upload.</summary>
    Upload,

    /// <summary>Pruned locally and mirror deletions is on, and the sync uploaded it earlier: delete the remote copy.</summary>
    Delete,

    /// <summary>Changed on the child since the last confirmation: flagged for a human, never overwritten.</summary>
    FlagDrift,

    /// <summary>Present on the child and never uploaded by the sync: left alone and reported.</summary>
    ReportExtra,

    /// <summary>Pruned locally, kept on the child because mirror deletions is off, and now older than the erasure window: reported as a retention finding.</summary>
    ReportRetentionBeyondWindow,
}

/// <summary>One planned step. <see cref="Base"/>, <see cref="Local"/> and <see cref="Remote"/> are content hashes, or null when absent.</summary>
public sealed record PlannedAction(SyncActionKind Kind, string ObjectKey, string? Base, string? Local, string? Remote);

/// <summary>The plan for one child. Objects needing nothing do not appear.</summary>
public sealed record SyncPlan(string TargetId, IReadOnlyList<PlannedAction> Actions)
{
    /// <summary>The actions of one kind.</summary>
    public IEnumerable<PlannedAction> Of(SyncActionKind kind) => Actions.Where(a => a.Kind == kind);
}

/// <summary>Whether the offsite set is healthy (doc 76 section 9.3 item 2).</summary>
public enum SyncHealthLevel
{
    /// <summary>Every active child holds the newest snapshot.</summary>
    Green,

    /// <summary>At least <c>min_targets_ok</c> children hold it, but some lag or are paused.</summary>
    Amber,

    /// <summary>Fewer than <c>min_targets_ok</c> children hold the newest snapshot.</summary>
    Red,
}

/// <summary>The offsite set's health: which children hold the newest snapshot and which lag.</summary>
public sealed record SyncStatus(SyncHealthLevel Level, string? NewestSnapshotId, IReadOnlyList<string> Holders, IReadOnlyList<string> Lagging, IReadOnlyList<string> Paused);

/// <summary>A drift the planner flagged, handed to a conflict sink so a human decides (doc 76 section 9.3 item 4).</summary>
public sealed record ArchiveDrift(string TargetId, string ObjectKey, string? Base, string? Local, string? Remote);

/// <summary>Receives flagged drift. The Reimport-backed sink stores one <c>reimport_conflict</c> row per drift with target kind <c>archive_object</c>.</summary>
public interface IArchiveConflictSink
{
    /// <summary>Records the drifts of one run.</summary>
    ValueTask RecordDriftAsync(IReadOnlyList<ArchiveDrift> drifts, CancellationToken ct);
}

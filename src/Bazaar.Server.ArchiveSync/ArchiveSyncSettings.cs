using Cdax.Settings;

namespace Bazaar.Server.ArchiveSync;

/// <summary>
/// The archive-sync settings (doc 76 section 9.5). Data leaves the install, so enabling the module and mirroring deletions need owner
/// approval, as the backup target does (<c>backup.target</c>, doc 33). <c>archive_sync.pause_on_unreachable</c> is fixed by the design.
/// </summary>
public static class ArchiveSyncSettings
{
    /// <summary>The module is off until the operator turns it on with owner approval.</summary>
    public static readonly SettingKey<bool> Enabled = new(
        "archive_sync.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Send backups to several offsite children. Each child is an offsite target that leaves the install, so enabling needs owner approval.",
        ApprovalTier.Tier2,
        requiresApprovalFor: v => v);

    /// <summary>How many children must confirm.</summary>
    public static readonly SettingKey<int> MinTargetsOk = new(
        "archive_sync.min_targets_ok", 1, SettingScope.Install, SettingRole.Operator,
        "How many offsite children must confirm a snapshot for the fan-out to succeed. A lagging child below this is degraded, not failed.",
        validate: v => v < 1 ? "must be at least 1." : null);

    /// <summary>Parallelism.</summary>
    public static readonly SettingKey<int> MaxParallelTargets = new(
        "archive_sync.max_parallel_targets", 4, SettingScope.Install, SettingRole.Operator,
        "How many offsite children upload at the same time.",
        validate: v => v < 1 ? "must be at least 1." : null);

    /// <summary>Mirrored deletions, capped by the erasure window.</summary>
    public static readonly SettingKey<bool> MirrorDeletions = new(
        "archive_sync.mirror_deletions", false, SettingScope.Install, SettingRole.Operator,
        "Delete an offsite copy when its local snapshot is pruned, so total offsite retention stays inside erasure.backup_window_days. Needs owner approval.",
        ApprovalTier.Tier2,
        requiresApprovalFor: v => v);

    /// <summary>Drift handling.</summary>
    public static readonly SettingKey<DriftPolicy> Drift = new(
        "archive_sync.drift_policy", DriftPolicy.Flag, SettingScope.Install, SettingRole.Operator,
        "What to do with an offsite object that changed outside the sync: flag it for a human (never overwritten) or ignore it.");

    /// <summary>Notify then pause: fixed by the design.</summary>
    public static readonly SettingKey<bool> PauseOnUnreachable = new(
        "archive_sync.pause_on_unreachable", true, SettingScope.Install, SettingRole.Operator,
        "Pause a child that becomes unreachable and tell the operator. Always true; it cannot be disabled.",
        validate: v => v ? null : "cannot be disabled.");

    /// <summary>Every key of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Enabled, MinTargetsOk, MaxParallelTargets, MirrorDeletions, Drift, PauseOnUnreachable];
}

/// <summary>The archive-sync module's contribution to the settings registry (doc 03).</summary>
public sealed class ArchiveSyncSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ArchiveSyncSettings.All;
}

/// <summary>The shipped defaults as <see cref="IArchiveSyncSettings"/>, used until the host binds the settings registry.</summary>
public sealed record DefaultArchiveSyncSettings : IArchiveSyncSettings
{
    /// <inheritdoc />
    public int MinTargetsOk { get; init; } = ArchiveSyncSettings.MinTargetsOk.Default;

    /// <inheritdoc />
    public int MaxParallelTargets { get; init; } = ArchiveSyncSettings.MaxParallelTargets.Default;

    /// <inheritdoc />
    public bool MirrorDeletions { get; init; } = ArchiveSyncSettings.MirrorDeletions.Default;

    /// <inheritdoc />
    public DriftPolicy DriftPolicy { get; init; } = ArchiveSyncSettings.Drift.Default;

    /// <summary>The erasure window until the host binds <c>erasure.backup_window_days</c>: the shortest safe value, 30 days (doc 33).</summary>
    public TimeSpan ErasureWindow { get; init; } = TimeSpan.FromDays(30);
}

/// <summary>Audit kinds of the module (doc 76 section 9.5). Every entry carries the acting <c>Principal</c>.</summary>
public static class ArchiveSyncAuditKinds
{
    /// <summary>A child was added.</summary>
    public const string TargetAdded = "archive_sync.target.added";

    /// <summary>A child was paused, with its reason.</summary>
    public const string TargetPaused = "archive_sync.target.paused";

    /// <summary>An operator resumed a child.</summary>
    public const string TargetResumed = "archive_sync.target.resumed";

    /// <summary>An offsite object changed outside the sync.</summary>
    public const string DriftFlagged = "archive_sync.drift.flagged";

    /// <summary>The per-child result of a snapshot fan-out.</summary>
    public const string SnapshotFanout = "archive_sync.snapshot.fanout";
}

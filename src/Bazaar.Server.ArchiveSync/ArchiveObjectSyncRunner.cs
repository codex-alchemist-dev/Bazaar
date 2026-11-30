using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ArchiveSync;

/// <summary>What one reconciliation run did for one child.</summary>
public sealed record SyncRunResult(string TargetId, bool Skipped, string? SkipReason, SyncPlan Plan, int Uploaded, int Deleted, int Drifted);

/// <summary>Operator actions on children (doc 76 section 9.3 item 3). Resuming is always an explicit, attributed operator action.</summary>
public sealed class ArchiveSyncControl(IArchiveTargetStore targets, IAuditLog audit, TimeProvider? time = null)
{
    private readonly ArchiveAudit _audit = new(audit, time ?? TimeProvider.System);

    /// <summary>Adds a child, enabled. The owner approval and counsel note for a new offsite child are the settings layer's job (doc 33).</summary>
    public async ValueTask AddTargetAsync(string targetId, string kind, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        await targets.SaveAsync(new ArchiveTargetState(targetId, kind, Enabled: true), ct);
        await _audit.AppendAsync(by, ArchiveSyncAuditKinds.TargetAdded, ct, ("target", targetId), ("kind", kind));
    }

    /// <summary>Pauses a child by hand.</summary>
    public async ValueTask PauseAsync(string targetId, string reason, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        await targets.PauseAsync(targetId, reason, ct);
        await _audit.AppendAsync(by, ArchiveSyncAuditKinds.TargetPaused, ct, ("target", targetId), ("reason", reason));
    }

    /// <summary>Resumes a paused child. Nothing else in the module calls this.</summary>
    public async ValueTask ResumeAsync(string targetId, Principal by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        await targets.ResumeAsync(targetId, by, ct);
        await _audit.AppendAsync(by, ArchiveSyncAuditKinds.TargetResumed, ct, ("target", targetId));
    }
}

/// <summary>
/// Runs the three-way reconciliation against one object-level child (doc 76 section 9.3 item 4): list the child, plan, then upload,
/// mirror deletions and flag drift. Each confirmed upload advances the child's <c>blobs</c> cursor and its manifest row, so a crash
/// resumes without re-uploading or skipping. Drift is never overwritten; it goes to the conflict sink and the audit log.
/// </summary>
public sealed class ArchiveObjectSyncRunner(
    IArchiveTargetStore targets, ISyncCursorStore cursors, IArchiveManifestStore manifests, IArchiveSyncSettings settings,
    IAuditLog audit, IArchiveConflictSink? conflictSink = null, TimeProvider? time = null)
{
    /// <summary>The cursor stream of object uploads.</summary>
    public const string Stream = "blobs";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ArchiveAudit _audit = new(audit, time ?? TimeProvider.System);

    /// <summary>Reconciles one child with the local source of truth.</summary>
    public async Task<SyncRunResult> RunAsync(IArchiveObjectTarget child, IReadOnlyList<LocalArchiveObject> local, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(local);
        var empty = new SyncPlan(child.TargetId, []);
        var state = await targets.GetAsync(child.TargetId, ct);
        if (state is null || !state.Active)
        {
            return new SyncRunResult(child.TargetId, true, state?.PausedReason ?? "not registered or disabled", empty, 0, 0, 0);
        }

        IReadOnlyList<ArchiveObject> remote;
        try
        {
            remote = await child.ListObjectsAsync(ct);
        }
        catch (ArchiveTargetUnreachableException ex)
        {
            await PauseAsync(child, ex.Message, ct);
            return new SyncRunResult(child.TargetId, true, ex.Message, empty, 0, 0, 0);
        }

        var now = _time.GetUtcNow();
        var plan = ArchiveSyncPlanner.Plan(
            child.TargetId, [.. local.Select(l => l.Item)], await manifests.ListAsync(child.TargetId, ct), remote, settings, now);
        var byKey = local.ToDictionary(l => l.Item.Key, StringComparer.Ordinal);
        var uploaded = 0;
        var deleted = 0;

        try
        {
            foreach (var action in plan.Of(SyncActionKind.Upload))
            {
                var item = byKey[action.ObjectKey];
                await child.PutObjectAsync(item, ct);
                var confirmed = _time.GetUtcNow();
                await manifests.UpsertAsync(new ManifestEntry(child.TargetId, item.Item.Key, item.Item.Sha256, confirmed), ct);
                await cursors.AdvanceAsync(new SyncCursor(child.TargetId, Stream, item.Item.Key, confirmed), ct);
                uploaded++;
            }

            foreach (var action in plan.Of(SyncActionKind.Delete))
            {
                await child.DeleteObjectAsync(action.ObjectKey, ct);
                await manifests.RemoveAsync(child.TargetId, action.ObjectKey, ct);
                deleted++;
            }
        }
        catch (ArchiveTargetUnreachableException ex)
        {
            await PauseAsync(child, ex.Message, ct);
        }

        var drifts = plan.Of(SyncActionKind.FlagDrift).Select(a => new ArchiveDrift(child.TargetId, a.ObjectKey, a.Base, a.Local, a.Remote)).ToList();
        if (drifts.Count > 0)
        {
            foreach (var d in drifts)
            {
                await _audit.AppendAsync(ArchiveAudit.Service, ArchiveSyncAuditKinds.DriftFlagged, ct,
                    ("target", d.TargetId), ("object", d.ObjectKey), ("base", d.Base ?? string.Empty), ("local", d.Local ?? string.Empty), ("remote", d.Remote ?? string.Empty));
            }

            if (conflictSink is not null)
            {
                await conflictSink.RecordDriftAsync(drifts, ct);
            }
        }

        return new SyncRunResult(child.TargetId, false, null, plan, uploaded, deleted, drifts.Count);
    }

    private async ValueTask PauseAsync(IArchiveSyncTarget child, string reason, CancellationToken ct)
    {
        await targets.PauseAsync(child.TargetId, reason, ct);
        await _audit.AppendAsync(ArchiveAudit.Service, ArchiveSyncAuditKinds.TargetPaused, ct, ("target", child.TargetId), ("reason", reason));
    }
}

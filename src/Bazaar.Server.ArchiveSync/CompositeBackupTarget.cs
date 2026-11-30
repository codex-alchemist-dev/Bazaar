using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Security.Audit;
using Cdax.Backup;

namespace Bazaar.Server.ArchiveSync;

/// <summary>Thrown when fewer than <c>archive_sync.min_targets_ok</c> children confirmed a fan-out.</summary>
public sealed class ArchiveSyncException : IOException
{
    /// <summary>Creates the exception with a message naming the children that failed.</summary>
    public ArchiveSyncException(string message)
        : base(message)
    {
    }

    /// <summary>Creates an empty exception.</summary>
    public ArchiveSyncException()
    {
    }

    /// <summary>Creates the exception with the failure behind it.</summary>
    public ArchiveSyncException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>A composite snapshot and which child holds it under which child snapshot id.</summary>
public sealed record CompositeSnapshotInfo(OffsiteSnapshot Snapshot, IReadOnlyDictionary<string, string> PerTarget);

/// <summary>
/// The composite offsite target (doc 76 section 9.2). The backup component sees one <see cref="IBackupTarget"/> named <c>composite</c> and
/// needs no change. Upload fans out to every active child in parallel; each child has its own cursor, advanced only after that child
/// confirms. The fan-out succeeds when at least <c>archive_sync.min_targets_ok</c> children confirm, and a lagging child is a degradation
/// shown by <see cref="AssessAsync"/>. A child that is unreachable is paused with a reason and is never resumed by this class.
/// </summary>
public sealed class CompositeBackupTarget : IBackupTarget
{
    /// <summary>The composite's name.</summary>
    public const string TargetName = "composite";

    private readonly IReadOnlyList<IArchiveSyncTarget> _children;
    private readonly IArchiveTargetStore _targets;
    private readonly ISyncCursorStore _cursors;
    private readonly IArchiveSnapshotMap _map;
    private readonly IArchiveSyncSettings _settings;
    private readonly ArchiveAudit _audit;
    private readonly TimeProvider _time;

    /// <summary>Creates the composite over its children and stores.</summary>
    public CompositeBackupTarget(
        IReadOnlyList<IArchiveSyncTarget> children, IArchiveTargetStore targets, ISyncCursorStore cursors, IArchiveSnapshotMap map,
        IArchiveSyncSettings settings, IAuditLog audit, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(children);
        ArgumentNullException.ThrowIfNull(audit);
        _children = children;
        _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        _cursors = cursors ?? throw new ArgumentNullException(nameof(cursors));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? TimeProvider.System;
        _audit = new ArchiveAudit(audit, _time);
    }

    /// <inheritdoc />
    public string Name => TargetName;

    private sealed record Outcome(IArchiveSyncTarget Child, ChildSnapshot? Snapshot, string? Failure, bool Unreachable);

    /// <inheritdoc />
    public async Task<OffsiteSnapshot> PutDirectoryAsync(string localDirectory, IReadOnlyList<string> tags, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(localDirectory);
        ArgumentNullException.ThrowIfNull(tags);
        var active = await ActiveChildrenAsync(ct);
        if (active.Count == 0)
        {
            throw new ArchiveSyncException("No active offsite child: every child is disabled or paused.");
        }

        using var gate = new SemaphoreSlim(Math.Max(1, _settings.MaxParallelTargets));
        var outcomes = await Task.WhenAll(active.Select(child => UploadAsync(child, gate, localDirectory, tags, ct)));

        var now = _time.GetUtcNow();
        var stream = StreamOf(tags);
        foreach (var o in outcomes)
        {
            if (o.Snapshot is not null)
            {
                // The child confirmed, so its cursor may move (doc 76 section 9.3 item 1).
                await _cursors.AdvanceAsync(new SyncCursor(o.Child.TargetId, stream, o.Snapshot.SnapshotId, now), ct);
                var state = await _targets.GetAsync(o.Child.TargetId, ct);
                if (state is not null)
                {
                    await _targets.SaveAsync(state with { LastOkAt = now }, ct);
                }
            }
            else if (o.Unreachable)
            {
                await _targets.PauseAsync(o.Child.TargetId, o.Failure ?? "unreachable", ct);
                await _audit.AppendAsync(ArchiveAudit.Service, ArchiveSyncAuditKinds.TargetPaused, ct,
                    ("target", o.Child.TargetId), ("reason", o.Failure ?? "unreachable"));
            }

            await _audit.AppendAsync(ArchiveAudit.Service, ArchiveSyncAuditKinds.SnapshotFanout, ct,
                ("target", o.Child.TargetId), ("result", o.Snapshot is not null ? "ok" : o.Unreachable ? "unreachable" : "failed"),
                ("child_snapshot", o.Snapshot?.SnapshotId ?? string.Empty), ("detail", o.Failure ?? string.Empty));
        }

        var ok = outcomes.Where(o => o.Snapshot is not null).ToList();
        var need = Math.Max(1, _settings.MinTargetsOk);
        if (ok.Count < need)
        {
            throw new ArchiveSyncException(
                $"Only {ok.Count} of {need} required offsite children confirmed. Failed: " +
                string.Join(", ", outcomes.Where(o => o.Snapshot is null).Select(o => o.Child.TargetId)) + ".");
        }

        var perTarget = ok.ToDictionary(o => o.Child.TargetId, o => o.Snapshot!.SnapshotId, StringComparer.Ordinal);
        var id = CompositeId(now, perTarget.Keys);
        await _map.PutAsync(id, perTarget, ct);
        return new OffsiteSnapshot(id, now, tags);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OffsiteSnapshot>> ListAsync(CancellationToken ct) =>
        [.. (await ListWithPresenceAsync(ct)).Select(i => i.Snapshot)];

    /// <summary>Lists snapshots newest first, unioned by snapshot id, with the child snapshot id each child holds.</summary>
    public async Task<IReadOnlyList<CompositeSnapshotInfo>> ListWithPresenceAsync(CancellationToken ct)
    {
        var active = await ActiveChildrenAsync(ct);
        var map = await _map.ListAsync(ct);
        var reverse = new Dictionary<(string Target, string ChildId), string>();
        foreach (var (compositeId, per) in map)
        {
            foreach (var (target, childId) in per)
            {
                reverse[(target, childId)] = compositeId;
            }
        }

        var listings = await Task.WhenAll(active.Select(async child =>
        {
            try
            {
                return (child.TargetId, Snapshots: await child.ListAsync(ct));
            }
            catch (ArchiveTargetUnreachableException ex)
            {
                await _targets.PauseAsync(child.TargetId, ex.Message, ct);
                await _audit.AppendAsync(ArchiveAudit.Service, ArchiveSyncAuditKinds.TargetPaused, ct,
                    ("target", child.TargetId), ("reason", ex.Message));
                return (child.TargetId, Snapshots: (IReadOnlyList<ChildSnapshot>)[]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (child.TargetId, Snapshots: (IReadOnlyList<ChildSnapshot>)[]);
            }
        }));

        var union = new Dictionary<string, (DateTimeOffset At, HashSet<string> Tags, Dictionary<string, string> Per)>(StringComparer.Ordinal);
        foreach (var (target, snapshots) in listings)
        {
            foreach (var s in snapshots)
            {
                var id = reverse.TryGetValue((target, s.SnapshotId), out var composite) ? composite : s.SnapshotId;
                if (!union.TryGetValue(id, out var entry))
                {
                    entry = (s.TakenAt, new HashSet<string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
                }

                entry.Tags.UnionWith(s.Tags);
                entry.Per[target] = s.SnapshotId;
                union[id] = (s.TakenAt > entry.At ? s.TakenAt : entry.At, entry.Tags, entry.Per);
            }
        }

        return [.. union
            .OrderByDescending(kv => kv.Value.At).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new CompositeSnapshotInfo(new OffsiteSnapshot(kv.Key, kv.Value.At, [.. kv.Value.Tags.Order(StringComparer.Ordinal)]), kv.Value.Per))];
    }

    /// <summary>
    /// The offsite set's health: amber when a child lags or is paused while at least <c>min_targets_ok</c> hold the newest snapshot,
    /// red when fewer do (doc 76 section 9.3 item 2).
    /// </summary>
    public async Task<SyncStatus> AssessAsync(CancellationToken ct)
    {
        var need = Math.Max(1, _settings.MinTargetsOk);
        var listing = await ListWithPresenceAsync(ct); // a child found unreachable while listing is paused before the states are read
        var states = await _targets.ListAsync(ct);
        var paused = states.Where(s => s.Enabled && s.PausedReason is not null).Select(s => s.TargetId).Order(StringComparer.Ordinal).ToList();
        var active = (await ActiveChildrenAsync(ct)).Select(c => c.TargetId).Order(StringComparer.Ordinal).ToList();

        if (listing.Count == 0)
        {
            return new SyncStatus(active.Count >= need ? SyncHealthLevel.Green : SyncHealthLevel.Red, null, [], [], paused);
        }

        var newest = listing[0];
        var holders = active.Where(newest.PerTarget.ContainsKey).ToList();
        var lagging = active.Where(t => !newest.PerTarget.ContainsKey(t)).ToList();
        var level = holders.Count < need ? SyncHealthLevel.Red : lagging.Count > 0 || paused.Count > 0 ? SyncHealthLevel.Amber : SyncHealthLevel.Green;
        return new SyncStatus(level, newest.Snapshot.SnapshotId, holders, lagging, paused);
    }

    private async Task<List<IArchiveSyncTarget>> ActiveChildrenAsync(CancellationToken ct)
    {
        var active = new List<IArchiveSyncTarget>();
        foreach (var child in _children)
        {
            var state = await _targets.GetAsync(child.TargetId, ct);
            if (state is null)
            {
                state = new ArchiveTargetState(child.TargetId, child.Kind, Enabled: true);
                await _targets.SaveAsync(state, ct);
                await _audit.AppendAsync(ArchiveAudit.Service, ArchiveSyncAuditKinds.TargetAdded, ct,
                    ("target", child.TargetId), ("kind", child.Kind));
            }

            if (state.Active)
            {
                active.Add(child);
            }
        }

        return active;
    }

    private static async Task<Outcome> UploadAsync(
        IArchiveSyncTarget child, SemaphoreSlim gate, string localDirectory, IReadOnlyList<string> tags, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var snapshot = await child.PutDirectoryAsync(localDirectory, tags, ct);
            return new Outcome(child, snapshot, null, false);
        }
        catch (ArchiveTargetUnreachableException ex)
        {
            return new Outcome(child, null, ex.Message, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only the exception type is kept: a message from a child can carry paths or account names.
            return new Outcome(child, null, ex.GetType().Name, false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static string StreamOf(IReadOnlyList<string> tags) =>
        tags.FirstOrDefault(t => t.StartsWith("stream:", StringComparison.Ordinal))?["stream:".Length..] is { Length: > 0 } s ? s : "base";

    private static string CompositeId(DateTimeOffset now, IEnumerable<string> targetIds)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', targetIds.Order(StringComparer.Ordinal))));
        return "arc-" + now.UtcDateTime.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }
}

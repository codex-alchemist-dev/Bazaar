using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmMounts.Recovery;

/// <summary>What one recovery pass found and did.</summary>
/// <param name="Succeeded">False when the VM directory or the mount store could not be read.</param>
/// <param name="Leaked">Ids of the attached mounts whose VM is not running, as found on this pass.</param>
/// <param name="Detached">How many of them were detached.</param>
/// <param name="Failed">How many detaches failed (the mount stays attached and stays leaked).</param>
public sealed record MountRecoveryReport(bool Succeeded, IReadOnlyList<Guid> Leaked, int Detached, int Failed);

/// <summary>
/// One recovery pass (doc 16, "Mount recovery and leaked-mount health"). An attached mount whose VM is not in the running set is a
/// leak. The startup pass detaches at once; a later pass detaches only a mount that the previous pass also saw as leaked, so a VM that is
/// mid-resume is never unmounted by a race. A failed read of either source detaches nothing. Detaches use
/// <see cref="DetachReason.VmGone"/>: no write-back, no guest call, no scrub.
/// </summary>
public sealed class MountRecoveryPass(
    IScopedMountStore store,
    IAgentVmDirectory directory,
    IMountManager manager,
    IAuditLog audit,
    MountRecoveryOptions options,
    TimeProvider time)
{
    /// <summary>Audit actor.</summary>
    public const string Actor = "vm-mounts-recovery";

    /// <summary>Audit kind written once per pass that found a leak, detached a mount or failed.</summary>
    public const string AuditKind = "vm.mount.recovery_pass";

    private readonly object _gate = new();
    private HashSet<Guid> _previous = [];
    private MountRecoveryReport? _last;

    /// <summary>The leaked mounts and success flag of the last finished pass, or null before the first.</summary>
    public MountRecoveryReport? Last
    {
        get
        {
            lock (_gate)
            {
                return _last;
            }
        }
    }

    /// <summary>Runs one pass. Never throws except for cancellation.</summary>
    /// <param name="startup">True for the first pass after the host starts: leaked mounts are detached at once.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<MountRecoveryReport> RunAsync(bool startup, CancellationToken ct)
    {
        IReadOnlyList<ScopedMountRow> attached;
        HashSet<Guid> running;
        try
        {
            attached = await store.ListAttachedAsync(ct).ConfigureAwait(false);
            running = [.. (await directory.ListRunningAsync(ct).ConfigureAwait(false)).Select(v => v.VmId)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await FinishAsync(new MountRecoveryReport(false, [], 0, 0), startup, null, ex.GetType().Name, ct).ConfigureAwait(false);
        }

        var leaked = attached.Where(r => r.DetachedAt is null && !running.Contains(r.VmId)).ToList();
        HashSet<Guid> before;
        lock (_gate)
        {
            before = _previous;
        }

        var due = leaked.Where(r => startup || before.Contains(r.Id)).Take(options.MaxDetachesPerPass).ToList();
        var detached = 0;
        var failed = 0;
        foreach (var row in due)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await manager.DetachAsync(row.Id, DetachReason.VmGone, ct).ConfigureAwait(false);
                detached++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
            }
        }

        // A detached mount is no longer a leak. A due mount whose detach failed stays leaked; so does every mount not yet due.
        var dueIds = due.Select(r => r.Id).ToHashSet();
        var stillLeaked = leaked.Where(r => !dueIds.Contains(r.Id)).Select(r => r.Id).ToList();
        stillLeaked.AddRange(await ReadStillAttachedAsync([.. dueIds], ct).ConfigureAwait(false));
        return await FinishAsync(new MountRecoveryReport(true, stillLeaked, detached, failed), startup, [.. stillLeaked], null, ct).ConfigureAwait(false);
    }

    private async Task<List<Guid>> ReadStillAttachedAsync(List<Guid> ids, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var id in ids)
        {
            ScopedMountRow? row;
            try
            {
                row = await store.GetAsync(id, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.Add(id);
                continue;
            }

            if (row is { DetachedAt: null })
            {
                result.Add(id);
            }
        }

        return result;
    }

    private async Task<MountRecoveryReport> FinishAsync(MountRecoveryReport report, bool startup, HashSet<Guid>? previous, string? error, CancellationToken ct)
    {
        lock (_gate)
        {
            _last = report;
            if (previous is not null)
            {
                _previous = previous;
            }
        }

        if (report.Leaked.Count > 0 || report.Detached > 0 || report.Failed > 0 || !report.Succeeded)
        {
            await TryAuditAsync(report, startup, error, ct).ConfigureAwait(false);
        }

        return report;
    }

    private async Task TryAuditAsync(MountRecoveryReport report, bool startup, string? error, CancellationToken ct)
    {
        try
        {
            var payload = new JsonObject
            {
                ["succeeded"] = report.Succeeded,
                ["startup"] = startup,
                ["leaked"] = report.Leaked.Count,
                ["detached"] = report.Detached,
                ["failed"] = report.Failed,
            };
            if (error is not null)
            {
                payload["error"] = error;
            }

            await audit.AppendAsync(new AuditEntry(time.GetUtcNow(), Actor, AuditKind, payload.ToJsonString()), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An audit failure must not hide the pass result; the probe still reports the leak.
        }
    }
}

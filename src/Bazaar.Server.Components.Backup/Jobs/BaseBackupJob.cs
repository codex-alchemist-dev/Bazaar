using System.Text.Json;
using Bazaar.Server.Components.Backup.Offsite;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Components.Backup.Restore;
using Cdax.Backup;
using Cdax.Backup.Retention;

namespace Bazaar.Server.Components.Backup.Jobs;

/// <summary>
/// Takes one base backup, then applies retention (doc 33 WP3). Old sets are deleted only after the new one verified,
/// so a failed run never shrinks the set of recoverable copies. Each set carries a <c>bazaar-backup-set.json</c>
/// sidecar with its time, size and start WAL, which is how later runs rediscover sets after a restart.
/// </summary>
public sealed class BaseBackupJob(
    IBackupEngine engine,
    string setsRoot,
    int baseSetsKept,
    TimeProvider time,
    IBackupRunLog runLog,
    IProcessRunner? processes = null,
    string? archiveDirectory = null,
    string? pgBinDirectory = null,
    IBackupTargetResolver? offsite = null,
    int offsiteAttempts = 3,
    TimeSpan offsiteRetryDelay = default)
{
    public const string SidecarName = "bazaar-backup-set.json";

    /// <summary>Runs one backup and retention pass. Returns the finished run record; failures are recorded, then returned as Failed.</summary>
    public async Task<BackupRun> RunAsync(CancellationToken ct)
    {
        var runId = Guid.CreateVersion7();
        var started = time.GetUtcNow();
        Record(runId, BackupKind.BaseBackup, BackupState.Running, started, null, 0, null, null);

        try
        {
            Directory.CreateDirectory(setsRoot);
            var destination = Path.Combine(setsRoot, "set-" + runId.ToString("N"));
            var set = await engine.TakeBaseBackupAsync(destination, ct).ConfigureAwait(false);
            // Temp file, flush, rename: a crash leaves either no sidecar or a whole one, never a torn half that retention would trip over.
            DurableFile.WriteAtomically(
                Path.Combine(set.Path, SidecarName),
                JsonSerializer.SerializeToUtf8Bytes(new SidecarV1(set.SetId, set.TakenAt, set.Bytes, set.StartWal)));

            var existing = DiscoverSets(setsRoot).ToList();
            var plan = RetentionPlanner.Plan(existing, baseSetsKept);
            foreach (var old in plan.Delete)
                Directory.Delete(old.Path, recursive: true);
            await CleanWalAsync(plan.WalKeepFrom, ct).ConfigureAwait(false);

            var done = Record(runId, BackupKind.BaseBackup, BackupState.Succeeded, started, time.GetUtcNow(), set.Bytes, set.SetId,
                $"engine={engine.Name}; kept={plan.Keep.Count}; deleted={plan.Delete.Count}");

            // The local set is final and recorded before any upload, so an offsite failure can never undo or hide it.
            await UploadOffsiteAsync(set, ct).ConfigureAwait(false);
            return done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Type and message only: process errors carry no arguments, and no secret is written here.
            return Record(runId, BackupKind.BaseBackup, BackupState.Failed, started, time.GetUtcNow(), 0, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Ships the finished set offsite (doc 33, "Offsite composition [PROPOSED]"). Reads the policy now, so the live cookie flag
    /// applies. A target named <c>none</c> is skipped without a run record. Failures are recorded as an Offsite run after the
    /// attempts are used up and never touch the local set.
    /// </summary>
    private async Task UploadOffsiteAsync(BackupSet set, CancellationToken ct)
    {
        if (offsite is null)
            return;

        var runId = Guid.CreateVersion7();
        var started = time.GetUtcNow();
        var attempts = Math.Max(1, offsiteAttempts);
        var recorded = false;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                var target = await offsite.ResolveAsync(ct).ConfigureAwait(false);
                if (target.Name == NoOpBackupTarget.TargetName)
                    return;
                if (!recorded)
                {
                    Record(runId, BackupKind.Offsite, BackupState.Running, started, null, 0, set.SetId, $"target={target.Name}");
                    recorded = true;
                }

                var snapshot = await target.PutDirectoryAsync(set.Path, ["bazaar", "base-backup", "set-" + set.SetId], ct).ConfigureAwait(false);
                Record(runId, BackupKind.Offsite, BackupState.Succeeded, started, time.GetUtcNow(), set.Bytes, set.SetId,
                    $"target={target.Name}; snapshot={snapshot.SnapshotId}; attempt={attempt}");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Type and message only: process errors carry no arguments, and no secret is written here.
                if (attempt < attempts)
                {
                    if (offsiteRetryDelay > TimeSpan.Zero)
                        await Task.Delay(offsiteRetryDelay, time, ct).ConfigureAwait(false);
                    continue;
                }

                Record(runId, BackupKind.Offsite, BackupState.Failed, started, time.GetUtcNow(), 0, set.SetId,
                    $"{ex.GetType().Name}: {ex.Message}; attempts={attempts}");
            }
        }
    }

    /// <summary>Base sets on disk, read from their sidecars. Directories without a valid sidecar (missing, torn or unreadable) are ignored, never deleted.</summary>
    public static IEnumerable<BackupSet> DiscoverSets(string setsRoot)
    {
        if (!Directory.Exists(setsRoot))
            yield break;
        foreach (var dir in Directory.EnumerateDirectories(setsRoot, "set-*"))
        {
            var sidecar = Path.Combine(dir, SidecarName);
            if (!File.Exists(sidecar))
                continue;
            SidecarV1? v;
            try
            {
                v = JsonSerializer.Deserialize<SidecarV1>(File.ReadAllText(sidecar));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // A torn or unreadable sidecar (a crash while it was written) means no valid set here: ignored, never deleted.
                continue;
            }

            if (v is null)
                continue;
            yield return new BackupSet(v.SetId, dir, v.TakenAt, v.Bytes, v.StartWal);
        }
    }

    private async Task CleanWalAsync(string walKeepFrom, CancellationToken ct)
    {
        if (processes is null || archiveDirectory is null || pgBinDirectory is null)
            return;
        var tool = Path.Combine(pgBinDirectory, OperatingSystem.IsWindows() ? "pg_archivecleanup.exe" : "pg_archivecleanup");
        var result = await processes.RunAsync(tool, [archiveDirectory, walKeepFrom], null, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw ProcessFailedException.From("pg_archivecleanup", result);
    }

    private BackupRun Record(Guid runId, BackupKind kind, BackupState state, DateTimeOffset started, DateTimeOffset? finished, long bytes, string? setId, string? detail)
    {
        var run = new BackupRun(runId, kind, state, started, finished, bytes, setId, detail);
        runLog.Record(run);
        return run;
    }

    private sealed record SidecarV1(string SetId, DateTimeOffset TakenAt, long Bytes, string StartWal);
}

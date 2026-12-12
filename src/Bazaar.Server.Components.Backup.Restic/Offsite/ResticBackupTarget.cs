using System.Text.Json;
using Bazaar.Server.Components.Backup.Processes;
using Cdax.Backup;

namespace Bazaar.Server.Components.Backup.Offsite;

/// <summary>
/// Offsite store through the restic CLI (doc 33, <c>backup.offsite_target = restic-s3</c>). Outbound only. The repository
/// and password reach restic through the environment (for example <c>RESTIC_PASSWORD_FILE</c>), never as arguments.
/// Cookie profiles stay out of every upload unless <paramref name="includeCookieProfiles"/> is true (doc 33, "Cookie profile
/// exclusion [PROPOSED]"); the backup component has no settings access yet, so the operator value is passed in here.
/// </summary>
public sealed class ResticBackupTarget(IProcessRunner runner, string resticPath, string repository, IReadOnlyDictionary<string, string> environment, string name = "restic", bool includeCookieProfiles = false) : IBackupTarget
{
    /// <summary>The file rules applied to every upload; exposed so other snapshot paths can select files the same way.</summary>
    public BackupFileFilter FileFilter { get; } = new(includeCookieProfiles);

    public string Name => name;

    public async Task<OffsiteSnapshot> PutDirectoryAsync(string localDirectory, IReadOnlyList<string> tags, CancellationToken ct)
    {
        if (!Directory.Exists(localDirectory))
            throw new DirectoryNotFoundException("Offsite source directory is missing.");
        await EnsureRepositoryAsync(ct).ConfigureAwait(false);
        var args = new List<string> { "-r", repository, "backup" };
        foreach (var pattern in FileFilter.ResticExcludePatterns)
            args.Add("--exclude=" + pattern);
        args.Add(localDirectory);
        args.Add("--json");
        foreach (var tag in tags)
            args.Add("--tag=" + tag);
        var result = await runner.RunAsync(resticPath, args, environment, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw ProcessFailedException.From("restic backup", result);

        // restic --json prints one summary object per run; the last line that carries snapshot_id is the new snapshot.
        foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("snapshot_id", out var id))
                return new OffsiteSnapshot(id.GetString() ?? throw new InvalidDataException("restic returned a null snapshot id."), DateTimeOffset.UtcNow, tags);
        }
        throw new InvalidDataException("restic output had no snapshot_id.");
    }

    /// <summary>
    /// Creates the repository when it does not exist yet. A first live run showed that <c>restic backup</c> alone fails on an empty repository
    /// location. A repository that exists but cannot be opened (wrong password) is not initialised over: <c>init</c> refuses it and the upload fails.
    /// </summary>
    public async Task EnsureRepositoryAsync(CancellationToken ct)
    {
        var probe = await runner.RunAsync(resticPath, ["-r", repository, "cat", "config"], environment, ct).ConfigureAwait(false);
        if (probe.ExitCode == 0)
            return;
        var init = await runner.RunAsync(resticPath, ["-r", repository, "init"], environment, ct).ConfigureAwait(false);
        if (init.ExitCode != 0)
            throw ProcessFailedException.From("restic init", init);
    }

    /// <summary>
    /// Restores a snapshot (an id, or <c>latest</c> among snapshots carrying <paramref name="tag"/>) into <paramref name="targetDirectory"/>, which must be empty or new.
    /// restic recreates the original absolute path of the uploaded folder below the target; the returned folder is that one.
    /// </summary>
    public async Task<string> RestoreSnapshotAsync(string snapshot, string? tag, string targetDirectory, CancellationToken ct)
    {
        if (Directory.Exists(targetDirectory) && Directory.EnumerateFileSystemEntries(targetDirectory).Any())
            throw new IOException("Offsite restore target is not empty.");
        Directory.CreateDirectory(targetDirectory);
        var args = new List<string> { "-r", repository, "restore", snapshot, "--target", targetDirectory };
        if (tag is not null)
            args.AddRange(["--tag", tag]);
        var result = await runner.RunAsync(resticPath, args, environment, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw ProcessFailedException.From("restic restore", result);

        // The uploaded folder's absolute path sits below the target; the single leaf folder that holds the files is the restored copy.
        var leaf = targetDirectory;
        while (true)
        {
            var entries = Directory.GetFileSystemEntries(leaf);
            if (entries.Length == 1 && Directory.Exists(entries[0]))
                leaf = entries[0];
            else
                return leaf;
        }
    }

    /// <summary>
    /// Applies the daily and weekly retention to the snapshots carrying <paramref name="tag"/> (and prunes). Other streams, such as the WAL archive,
    /// are not touched: their retention follows the oldest bundle that is kept, which is not built yet (doc 33).
    /// </summary>
    public async Task ApplyRetentionAsync(string tag, int keepDaily, int keepWeekly, CancellationToken ct)
    {
        var result = await runner.RunAsync(
            resticPath,
            ["-r", repository, "forget", "--tag", tag, "--keep-daily", keepDaily.ToString(System.Globalization.CultureInfo.InvariantCulture), "--keep-weekly", keepWeekly.ToString(System.Globalization.CultureInfo.InvariantCulture), "--prune"],
            environment,
            ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw ProcessFailedException.From("restic forget", result);
    }

    /// <summary>
    /// Keeps the newest <paramref name="keepLast"/> snapshots carrying <paramref name="tag"/> and forgets the rest (and prunes). For the WAL stream:
    /// every WAL snapshot is the whole archive folder at that time (Bazaar never prunes the local archive), so the newest snapshot holds every segment
    /// any older one holds and the older ones are only history (doc 33, "Offsite WAL retention [PROPOSED]"). Fewer than one is refused.
    /// </summary>
    public async Task ApplyKeepLastAsync(string tag, int keepLast, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keepLast, 1);
        var result = await runner.RunAsync(
            resticPath,
            ["-r", repository, "forget", "--tag", tag, "--keep-last", keepLast.ToString(System.Globalization.CultureInfo.InvariantCulture), "--prune"],
            environment,
            ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw ProcessFailedException.From("restic forget", result);
    }

    public async Task<IReadOnlyList<OffsiteSnapshot>> ListAsync(CancellationToken ct)
    {
        var result = await runner.RunAsync(resticPath, ["-r", repository, "snapshots", "--json"], environment, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw ProcessFailedException.From("restic snapshots", result);

        using var doc = JsonDocument.Parse(result.StandardOutput);
        var list = new List<OffsiteSnapshot>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var tags = item.TryGetProperty("tags", out var t) ? t.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList() : [];
            list.Add(new OffsiteSnapshot(item.GetProperty("id").GetString() ?? string.Empty, item.GetProperty("time").GetDateTimeOffset(), tags));
        }
        return list.OrderByDescending(s => s.TakenAt).ToList();
    }
}

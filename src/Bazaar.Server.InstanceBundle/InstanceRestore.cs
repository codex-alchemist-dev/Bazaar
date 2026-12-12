using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using Bazaar.Server.Components.Backup.Processes;
using Bazaar.Server.Components.Backup.Restore;

namespace Bazaar.Server.InstanceBundle;

/// <summary>
/// <c>instance restore --from &lt;folder&gt; --kek &lt;keys folder&gt;</c> (doc 33, "Local instance bundle" [PROPOSED]). The host must be stopped and
/// the data root and boot root empty: a restore never writes over a live install (doc 33 restore rule 1). Everything is verified against the
/// manifest before the first byte is written. The command never starts the host; the first start runs the normal data volume guard.
/// </summary>
internal sealed class InstanceRestore(IProcessRunner processes, TimeProvider time, TextWriter output)
{
    /// <summary>The WAL archive a restore may replay: an operator's archive folder (<c>--wal</c>), and an optional UTC target time (<c>--target-time</c>).</summary>
    public sealed record WalOptions(string? ArchiveFolder, DateTimeOffset? TargetTime);

    public async Task RunAsync(InstancePaths paths, string from, string kekFolder, WalOptions? wal, CancellationToken ct)
    {
        var source = Path.GetFullPath(from);
        if (wal?.ArchiveFolder is { } given && !Directory.Exists(given))
        {
            throw new InstanceBundleException("--wal must name an existing WAL archive folder.");
        }

        var manifest = await VerifyAsync(source, paths, ct).ConfigureAwait(false);
        var keys = Path.GetFullPath(kekFolder);
        if (!Directory.Exists(keys) || !Directory.EnumerateFiles(keys).Any())
        {
            throw new InstanceBundleException("--kek must name a folder with the escrowed key files (kek.bin and its companions).");
        }

        if (paths.BootRoot is null)
        {
            throw new InstanceBundleException("Bazaar:Host:BootRoot is not set; this command restores a guarded install and needs the boot root.");
        }

        if (!BundleFiles.IsEmpty(paths.DataRoot) || !BundleFiles.IsEmpty(paths.BootRoot))
        {
            throw new InstanceBundleException("the data root or the boot root is not empty; a restore never writes over a live install. Restore into empty folders.");
        }

        if (await IsListeningAsync(paths.Port, ct).ConfigureAwait(false))
        {
            throw new InstanceBundleException($"something is listening on port {paths.Port.ToString(CultureInfo.InvariantCulture)}; stop the host and its PostgreSQL first.");
        }

        var restoreId = Guid.CreateVersion7().ToString("D");
        await output.WriteLineAsync(($"instance restore {restoreId}: bundle {manifest.BundleId} verified ({manifest.Files.Count.ToString(CultureInfo.InvariantCulture)} files).").AsMemory(), ct).ConfigureAwait(false);
        BundleFiles.CreatePrivateDirectory(paths.DataRoot);
        BundleFiles.CreatePrivateDirectory(paths.BootRoot);
        var log = Path.Combine(paths.DataRoot, "logs", "restore-" + restoreId + ".jsonl");
        BundleFiles.CreatePrivateDirectory(Path.GetDirectoryName(log)!);
        await Step(log, restoreId, "start", $"bundle={manifest.BundleId}", ct).ConfigureAwait(false);

        try
        {
            BundleFiles.CopyTree(Path.Combine(source, InstanceBundleFormat.DataFolder), paths.DataRoot, [], ct);
            BundleFiles.CopyTree(Path.Combine(source, InstanceBundleFormat.BootFolder), paths.BootRoot, [], ct);
            await Step(log, restoreId, "files", "data root and boot root files restored", ct).ConfigureAwait(false);

            var keysTarget = Path.Combine(paths.BootRoot, "keys");
            BundleFiles.CreatePrivateDirectory(keysTarget);
            foreach (var key in Directory.EnumerateFiles(keys))
            {
                var target = Path.Combine(keysTarget, Path.GetFileName(key));
                File.Copy(key, target, overwrite: false);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }

            await Step(log, restoreId, "keys", "KEK files installed from the escrowed copy", ct).ConfigureAwait(false);

            // A bundle taken by `instance export` carries its WAL tail; an operator's archive (--wal) replaces it. Neither: base only.
            var walFolder = wal?.ArchiveFolder is { } own ? Path.GetFullPath(own) : null;
            var bundled = Path.Combine(source, ExportLayout.WalFolder);
            if (walFolder is null && Directory.Exists(bundled))
            {
                // Copied beside the cluster, because the bundle folder need not be there when the host first starts.
                walFolder = Path.Combine(paths.DataRoot, "pg", paths.Major.ToString(CultureInfo.InvariantCulture), "wal-restore");
                BundleFiles.CopyTree(bundled, walFolder, [], ct);
            }

            var baseSet = Path.Combine(source, InstanceBundleFormat.PostgresFolder);
            var request = walFolder is null
                ? new RestoreRequest(baseSet, paths.PgData, paths.Major, null, null, BaseOnly: true)
                : new RestoreRequest(baseSet, paths.PgData, paths.Major, wal?.TargetTime, RestoreCommandFor(walFolder), RecoverToEnd: wal?.TargetTime is null);
            await RestoreRunner.RunAsync(request, ct).ConfigureAwait(false);
            // PostgreSQL refuses a data directory that others can read.
            LockDownTree(Path.Combine(paths.DataRoot, "pg"));
            var databaseDetail = walFolder is null ? "base set restored (base only; no WAL archive to replay)" : wal?.TargetTime is null ? "base set restored; WAL replays to the end of the archive on first start" : "base set restored; WAL replays to the target time on first start";
            await Step(log, restoreId, "database", databaseDetail, ct).ConfigureAwait(false);
            await output.WriteLineAsync(($"instance restore {restoreId}: {databaseDetail}.").AsMemory(), ct).ConfigureAwait(false);

            await RestoreVaultAsync(paths, source, restoreId, log, ct).ConfigureAwait(false);
            await Step(log, restoreId, "done", "restored; start the host to continue (the data volume guard runs first)", ct).ConfigureAwait(false);
            await output.WriteLineAsync(($"instance restore {restoreId}: done. Start the host; it runs the data volume guard before anything else.").AsMemory(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Step(log, restoreId, "failed", ex.GetType().Name, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The <c>restore_command</c> that fetches one segment from <paramref name="folder"/>, quoted for the platform's shell.</summary>
    internal static string RestoreCommandFor(string folder) =>
        OperatingSystem.IsWindows()
            ? $"copy \"{Path.Combine(folder, "%f")}\" \"%p\""
            : $"cp '{folder.Replace("'", "'\\''", StringComparison.Ordinal)}/%f' \"%p\"";

    private async Task<InstanceBundleManifest> VerifyAsync(string source, InstancePaths paths, CancellationToken ct)
    {
        var manifestPath = Path.Combine(source, InstanceBundleFormat.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new InstanceBundleException("the folder has no manifest.json; it is not a complete bundle.");
        }

        InstanceBundleManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(manifestPath, ct).ConfigureAwait(false), InstanceBundleJsonContext.Default.InstanceBundleManifest)
                ?? throw new InstanceBundleException("manifest.json is empty.");
        }
        catch (JsonException)
        {
            throw new InstanceBundleException("manifest.json is not valid.");
        }

        if (manifest.FormatVersion != InstanceBundleFormat.Version)
        {
            throw new InstanceBundleException($"the bundle format is {manifest.FormatVersion.ToString(CultureInfo.InvariantCulture)}; this build reads {InstanceBundleFormat.Version.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (manifest.PostgresMajor != paths.Major)
        {
            throw new InstanceBundleException($"the bundle holds PostgreSQL {manifest.PostgresMajor.ToString(CultureInfo.InvariantCulture)}; this install runs {paths.Major.ToString(CultureInfo.InvariantCulture)}.");
        }

        var listed = new HashSet<string>(manifest.Files.Select(f => f.Path), StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (file.Path.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(file.Path))
            {
                throw new InstanceBundleException("the manifest names a path outside the bundle.");
            }

            var full = Path.Combine(source, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full) || new FileInfo(full).Length != file.Bytes || !string.Equals(await BundleFiles.HashAsync(full, ct).ConfigureAwait(false), file.Sha256, StringComparison.Ordinal))
            {
                throw new InstanceBundleException($"{file.Path} is missing or does not match the manifest. Nothing was restored.");
            }
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative != InstanceBundleFormat.ManifestFileName && !listed.Contains(relative))
            {
                throw new InstanceBundleException($"{relative} is in the folder but not in the manifest. Nothing was restored.");
            }
        }

        var verify = await processes.RunAsync(paths.Tool("pg_verifybackup"), [Path.Combine(source, InstanceBundleFormat.PostgresFolder)], null, ct).ConfigureAwait(false);
        if (verify.ExitCode != 0)
        {
            throw ProcessFailedException.From("pg_verifybackup", verify);
        }

        return manifest;
    }

    private async Task RestoreVaultAsync(InstancePaths paths, string source, string restoreId, string log, CancellationToken ct)
    {
        var bundle = Path.Combine(source, InstanceBundleFormat.VaultBundleFileName);
        if (!File.Exists(bundle))
        {
            await Step(log, restoreId, "vault", "no Vault in the bundle", ct).ConfigureAwait(false);
            return;
        }

        var vault = Path.Combine(paths.DataRoot, "vault");
        var clone = await processes.RunAsync("git", ["clone", "--quiet", bundle, vault], null, ct).ConfigureAwait(false);
        if (clone.ExitCode != 0)
        {
            throw ProcessFailedException.From("git clone", clone);
        }

        // The bundle file is not a remote the Vault should ever push to.
        var remote = await processes.RunAsync("git", ["-C", vault, "remote", "remove", "origin"], null, ct).ConfigureAwait(false);
        if (remote.ExitCode != 0)
        {
            throw ProcessFailedException.From("git remote remove", remote);
        }

        await Step(log, restoreId, "vault", "Vault restored from its bundle", ct).ConfigureAwait(false);
    }

    private async Task Step(string log, string restoreId, string step, string detail, CancellationToken ct)
    {
        // Step names and ids only; never a secret or a path.
        var line = JsonSerializer.Serialize(
            new RestoreLogLine(restoreId, step, detail, time.GetUtcNow()),
            RestoreLogJsonContext.Default.RestoreLogLine);
        await File.AppendAllTextAsync(log, line + "\n", ct).ConfigureAwait(false);
        await output.WriteLineAsync(($"instance restore {restoreId}: {step}").AsMemory(), ct).ConfigureAwait(false);
    }

    private static void LockDownTree(string root)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Prepend(root))
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task<bool> IsListeningAsync(int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync("127.0.0.1", port, ct).ConfigureAwait(false);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}

internal sealed record RestoreLogLine(string RestoreId, string Step, string Detail, DateTimeOffset At);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(RestoreLogLine))]
internal sealed partial class RestoreLogJsonContext : System.Text.Json.Serialization.JsonSerializerContext;

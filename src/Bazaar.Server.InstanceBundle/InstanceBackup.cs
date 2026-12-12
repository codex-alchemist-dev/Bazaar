using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Bazaar.Server.Components.Backup.Processes;

namespace Bazaar.Server.InstanceBundle;

/// <summary>
/// <c>instance backup --to &lt;folder&gt;</c> (doc 33, "Local instance bundle" [PROPOSED]): one folder holding a verified base set of the
/// managed cluster, the Vault as a git bundle, the data root files that are neither database nor derived, the volume descriptor and boot
/// configuration, and a manifest of checksums written last. The KEK is never copied. The host may be running.
/// </summary>
internal sealed class InstanceBackup(IProcessRunner processes, TimeProvider time, TextWriter output)
{
    /// <summary>Takes the bundle. <paramref name="connectionString"/> is the host's own connection to the managed cluster; its password goes to the tool by environment only.</summary>
    public async Task<InstanceBundleManifest> RunAsync(InstancePaths paths, string connectionString, string to, CancellationToken ct) =>
        await RunAsync(paths, connectionString, to, null, ct).ConfigureAwait(false);

    /// <summary>
    /// Takes the bundle. With <paramref name="export"/> it is an instance export (doc 33, "Live WAL archive, offsite run and instance export" [PROPOSED]):
    /// after the base set it forces a segment switch, waits until the archiver has the switched segment, and copies the archive into the bundle's <c>wal</c> folder.
    /// </summary>
    public async Task<InstanceBundleManifest> RunAsync(InstancePaths paths, string connectionString, string to, ExportOptions? export, CancellationToken ct)
    {
        var target = Path.GetFullPath(to);
        if (Directory.Exists(target) || File.Exists(target))
        {
            throw new InstanceBundleException("the target folder already exists; a bundle is never written over another.");
        }

        if (string.Equals(target, paths.DataRoot, StringComparison.Ordinal) || target.StartsWith(paths.DataRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InstanceBundleException("the target folder must be outside the data root, or it would not survive losing it.");
        }

        var parent = Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
        {
            throw new InstanceBundleException("the parent of the target folder does not exist.");
        }

        var connection = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var user = Text(connection, "Username") ?? Text(connection, "User ID") ?? throw new InstanceBundleException("the database connection names no user.");
        var password = Text(connection, "Password") ?? throw new InstanceBundleException("the database connection holds no password.");
        var port = Text(connection, "Port") is { } p ? int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture) : paths.Port;

        BundleFiles.CreatePrivateDirectory(target);
        try
        {
            var createdAt = time.GetUtcNow();
            await TakeBaseSetAsync(paths, user, password, port, Path.Combine(target, InstanceBundleFormat.PostgresFolder), createdAt, ct).ConfigureAwait(false);
            await BundleVaultAsync(paths, target, ct).ConfigureAwait(false);
            CopyFiles(paths, target, ct);
            if (export is not null)
            {
                await ExportWalTailAsync(paths, user, password, port, export, Path.Combine(target, ExportLayout.WalFolder), ct).ConfigureAwait(false);
            }

            var files = new List<InstanceBundleFile>();
            foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                files.Add(new InstanceBundleFile(
                    Path.GetRelativePath(target, file).Replace(Path.DirectorySeparatorChar, '/'),
                    await BundleFiles.HashAsync(file, ct).ConfigureAwait(false),
                    new FileInfo(file).Length));
            }

            var manifest = new InstanceBundleManifest(
                InstanceBundleFormat.Version,
                Guid.CreateVersion7().ToString("D"),
                createdAt,
                paths.Major,
                ReadSystemIdentifier(paths),
                files);
            // Last, and atomically: a folder without a manifest is not a bundle.
            var manifestPath = Path.Combine(target, InstanceBundleFormat.ManifestFileName);
            var temporary = manifestPath + ".tmp";
            await File.WriteAllBytesAsync(temporary, JsonSerializer.SerializeToUtf8Bytes(manifest, InstanceBundleJsonContext.Default.InstanceBundleManifest), ct).ConfigureAwait(false);
            File.Move(temporary, manifestPath);
            await output.WriteLineAsync(($"instance backup: {files.Count} files, bundle {manifest.BundleId}, written to {target}").AsMemory(), ct).ConfigureAwait(false);
            await output.WriteLineAsync(("instance backup: the KEK is not in the bundle; keep its offline sealed copy (doc 33, Keys).").AsMemory(), ct).ConfigureAwait(false);
            return manifest;
        }
        catch
        {
            // A half-written folder must not look like a backup. It has no manifest, so deleting it loses nothing that was ever recoverable.
            TryDelete(target);
            throw;
        }
    }

    private async Task TakeBaseSetAsync(InstancePaths paths, string user, string password, int port, string destination, DateTimeOffset takenAt, CancellationToken ct)
    {
        var label = "bazaar-instance-" + takenAt.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var environment = new Dictionary<string, string> { ["PGPASSWORD"] = password };
        var result = await processes.RunAsync(
            paths.Tool("pg_basebackup"),
            ["-h", "127.0.0.1", "-p", port.ToString(CultureInfo.InvariantCulture), "-U", user, "--no-password", "-D", destination, "-F", "p", "-X", "stream", "-c", "fast", "-l", label, "--manifest-checksums=SHA256"],
            environment,
            ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw ProcessFailedException.From("pg_basebackup", result);
        }

        var verify = await processes.RunAsync(paths.Tool("pg_verifybackup"), [destination], null, ct).ConfigureAwait(false);
        if (verify.ExitCode != 0)
        {
            throw ProcessFailedException.From("pg_verifybackup", verify);
        }

        await output.WriteLineAsync(("instance backup: base set taken and verified.").AsMemory(), ct).ConfigureAwait(false);
    }

    private async Task ExportWalTailAsync(InstancePaths paths, string user, string password, int port, ExportOptions export, string destination, CancellationToken ct)
    {
        var archive = Path.GetFullPath(export.ArchiveFolder);
        if (!Directory.Exists(archive))
        {
            throw new InstanceBundleException("--wal must name the existing WAL archive folder of the running cluster.");
        }

        var environment = new Dictionary<string, string> { ["PGPASSWORD"] = password };
        async Task<string> Query(string sql)
        {
            var result = await processes.RunAsync(
                paths.Tool("psql"),
                ["-h", "127.0.0.1", "-p", port.ToString(CultureInfo.InvariantCulture), "-U", user, "--no-password", "-d", "postgres", "-X", "-A", "-t", "-v", "ON_ERROR_STOP=1", "-c", sql],
                environment,
                ct).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                throw ProcessFailedException.From("psql", result);
            }

            return result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
        }

        if (!string.Equals(await Query("SHOW archive_mode").ConfigureAwait(false), "on", StringComparison.Ordinal))
        {
            throw new InstanceBundleException("the cluster is not archiving WAL (archive_mode is off). Start the host with Bazaar:Database:ServerSettings for the archive (doc 33), or use instance backup.");
        }

        // A segment switch does nothing when nothing was written since the last one, so a small record goes in first.
        var switched = await Query("SELECT pg_logical_emit_message(false, 'bazaar-export', 'cutover'); SELECT pg_walfile_name(pg_switch_wal())").ConfigureAwait(false);
        if (switched.Length != 24)
        {
            throw new InstanceBundleException("the cluster did not name the switched WAL segment.");
        }

        var deadline = time.GetUtcNow() + export.ArchiveTimeout;
        while (true)
        {
            var last = await Query("SELECT coalesce(last_archived_wal, '') FROM pg_stat_archiver").ConfigureAwait(false);
            if (last.Length == 24 && string.CompareOrdinal(last, switched) >= 0)
            {
                break;
            }

            if (time.GetUtcNow() >= deadline)
            {
                throw new InstanceBundleException($"the archiver did not archive {switched} within {export.ArchiveTimeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s; check the archive folder and the cluster log.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), time, ct).ConfigureAwait(false);
        }

        BundleFiles.CreatePrivateDirectory(destination);
        var copied = 0;
        foreach (var file in Directory.EnumerateFiles(archive))
        {
            var name = Path.GetFileName(file);
            if (name.Contains(".partial-", StringComparison.Ordinal))
            {
                continue;
            }

            File.Copy(file, Path.Combine(destination, name), overwrite: false);
            copied++;
        }

        await output.WriteLineAsync(($"instance export: {copied.ToString(CultureInfo.InvariantCulture)} WAL files copied; the archive holds everything up to segment {switched}.").AsMemory(), ct).ConfigureAwait(false);
    }

    private async Task BundleVaultAsync(InstancePaths paths, string target, CancellationToken ct)
    {
        var vault = Path.Combine(paths.DataRoot, "vault");
        if (!Directory.Exists(Path.Combine(vault, ".git")))
        {
            await output.WriteLineAsync(("instance backup: no Vault repository; none bundled.").AsMemory(), ct).ConfigureAwait(false);
            return;
        }

        // safe.directory: the command may run as another account than the folder's owner (an operator under sudo).
        var safe = "safe.directory=" + vault;
        var refs = await processes.RunAsync("git", ["-c", safe, "-C", vault, "for-each-ref", "--count=1"], null, ct).ConfigureAwait(false);
        if (refs.ExitCode != 0)
        {
            throw ProcessFailedException.From("git for-each-ref", refs);
        }

        if (string.IsNullOrWhiteSpace(refs.StandardOutput))
        {
            await output.WriteLineAsync(("instance backup: the Vault has no commits; none bundled.").AsMemory(), ct).ConfigureAwait(false);
            return;
        }

        var bundle = await processes.RunAsync("git", ["-c", safe, "-C", vault, "bundle", "create", Path.Combine(target, InstanceBundleFormat.VaultBundleFileName), "--all"], null, ct).ConfigureAwait(false);
        if (bundle.ExitCode != 0)
        {
            throw ProcessFailedException.From("git bundle", bundle);
        }

        await output.WriteLineAsync(("instance backup: Vault bundled.").AsMemory(), ct).ConfigureAwait(false);
    }

    private void CopyFiles(InstancePaths paths, string target, CancellationToken ct)
    {
        var data = BundleFiles.CopyTree(paths.DataRoot, Path.Combine(target, InstanceBundleFormat.DataFolder), BundleFiles.SkippedDataRootFolders, ct);
        var boot = new List<string>();
        if (paths.BootRoot is not null)
        {
            // Only ciphertext and references: the volume descriptor and the configuration. The keys folder is the KEK and stays out.
            boot.AddRange(BundleFiles.CopyTree(paths.BootRoot, Path.Combine(target, InstanceBundleFormat.BootFolder), ["keys"], ct));
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"instance backup: {data.Count} data root files and {boot.Count} boot files copied."));
    }

    private static string? ReadSystemIdentifier(InstancePaths paths)
    {
        try
        {
            using var marker = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.DataRoot, ".bazaar-volume")));
            return marker.RootElement.TryGetProperty("postgresSystemIdentifier", out var id) ? id.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Text(DbConnectionStringBuilder builder, string key) =>
        builder.TryGetValue(key, out var value) && value is string text && text.Length > 0 ? text : null;

    private static void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing more to do; the missing manifest already says this is not a bundle.
        }
    }
}

/// <summary>What an export adds to a bundle: the archive folder of the running cluster and how long to wait for the archiver.</summary>
internal sealed record ExportOptions(string ArchiveFolder, TimeSpan ArchiveTimeout);

/// <summary>Bundle layout used by the export only, kept out of the public format type so the abstractions API stays as it is.</summary>
internal static class ExportLayout
{
    /// <summary>The WAL tail of an export: finished archive files, replayed to the end on restore.</summary>
    public const string WalFolder = "wal";
}

/// <summary>A refusal with one safe line for the operator.</summary>
internal sealed class InstanceBundleException(string message) : Exception(message);

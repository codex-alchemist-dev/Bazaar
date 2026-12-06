using System.Globalization;
using System.Text;

namespace Bazaar.Server.Vms.HyperV.PowerShell;

/// <summary>
/// The real <see cref="IHyperVHost"/>, driven by <see cref="HyperVScript"/> through <c>powershell.exe -File</c>. The script is written to
/// <paramref name="scriptDirectory"/> under a name that carries its hash and is rewritten if its content differs, so it cannot drift
/// or be swapped. Every operation is a fixed argument list: names are checked against <see cref="HyperVNames"/> here and again in the script.
/// Child disks live under <paramref name="vmDirectory"/>, one folder per VM.
/// </summary>
public sealed class PowerShellHyperVHost(IHyperVCommandRunner runner, string scriptDirectory, string vmDirectory) : IHyperVHost, IDisposable
{
    private static readonly UTF8Encoding _utf8Bom = new(encoderShouldEmitUTF8Identifier: true);

    private readonly SemaphoreSlim _installGate = new(1, 1);

    /// <inheritdoc />
    public async Task<string> CreateDifferencingDiskAsync(string vmName, string parentDiskPath, CancellationToken ct)
    {
        RequireVmName(vmName);
        RequireVhdxPath(parentDiskPath, nameof(parentDiskPath));

        var folder = Path.Combine(vmDirectory, vmName);
        Directory.CreateDirectory(folder);
        var diskPath = Path.Combine(folder, "disk.vhdx");

        await RunAsync(["-Operation", "CreateDisk", "-Name", vmName, "-ParentPath", parentDiskPath, "-DiskPath", diskPath], "create disk", ct).ConfigureAwait(false);
        return diskPath;
    }

    /// <inheritdoc />
    public async Task CreateVmAsync(HyperVVmDefinition vm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vm);
        RequireVmName(vm.Name);

        // The VM may boot only from the disk this provider created for it. A free path would let a caller attach any VHDX on the host.
        var expected = Path.GetFullPath(Path.Combine(vmDirectory, vm.Name, "disk.vhdx"));
        if (string.IsNullOrEmpty(vm.DiskPath)
            || vm.DiskPath.Any(char.IsControl)
            || !string.Equals(Path.GetFullPath(vm.DiskPath), expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The disk must be the VM's own disk.vhdx under the VM directory.", nameof(vm));
        }

        await RunAsync(
            [
                "-Operation", "CreateVm",
                "-Name", vm.Name,
                "-DiskPath", vm.DiskPath,
                "-GuestOs", vm.Os.ToString(),
                "-Vcpu", vm.Vcpu.ToString(CultureInfo.InvariantCulture),
                "-MemoryMb", vm.MemoryMb.ToString(CultureInfo.InvariantCulture),
            ],
            "create VM",
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StartAsync(string vmName, CancellationToken ct) => Simple("Start", vmName, ct);

    /// <inheritdoc />
    public Task StopAsync(string vmName, bool force, CancellationToken ct)
    {
        RequireVmName(vmName);
        IReadOnlyList<string> args = force
            ? ["-Operation", "Stop", "-Name", vmName, "-Force"]
            : ["-Operation", "Stop", "-Name", vmName];
        return RunAsync(args, "stop", ct);
    }

    /// <inheritdoc />
    public Task SaveAsync(string vmName, CancellationToken ct) => Simple("Save", vmName, ct);

    /// <inheritdoc />
    public Task CheckpointAsync(string vmName, string checkpointName, CancellationToken ct) => WithCheckpoint("Checkpoint", vmName, checkpointName, ct);

    /// <inheritdoc />
    public Task RestoreAsync(string vmName, string checkpointName, CancellationToken ct) => WithCheckpoint("Restore", vmName, checkpointName, ct);

    /// <inheritdoc />
    public async Task RemoveAsync(string vmName, bool deleteDisk, CancellationToken ct)
    {
        RequireVmName(vmName);
        var folder = Path.Combine(vmDirectory, vmName);
        var args = new List<string> { "-Operation", "Remove", "-Name", vmName, "-DiskPath", Path.Combine(folder, "disk.vhdx") };
        if (deleteDisk)
        {
            args.Add("-DeleteDisk");
        }

        await RunAsync(args, "remove", ct).ConfigureAwait(false);
        if (deleteDisk && Directory.Exists(folder))
        {
            // The script removes the disks; the empty per-VM folder goes with them.
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
    }

    /// <inheritdoc />
    public Task DeleteParentDiskAsync(string parentDiskPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireVhdxPath(parentDiskPath, nameof(parentDiskPath));
        if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(parentDiskPath), "^[0-9a-f]{32}\\.vhdx$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            throw new ArgumentException("A parent disk file is named <32 hex digits>.vhdx.", nameof(parentDiskPath));
        }

        // Child disks and their per-VM folders live under the VM directory; a parent never does.
        var vmRoot = Path.GetFullPath(vmDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(parentDiskPath).StartsWith(vmRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The parent disk must not be inside the VM directory.", nameof(parentDiskPath));
        }

        var file = new FileInfo(parentDiskPath);
        if (!file.Exists)
        {
            return Task.CompletedTask;
        }

        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException("The parent disk is a link; refusing to delete through it.");
        }

        // A golden image parent is read-only by design (doc 16), so the attribute is cleared before the delete.
        file.Attributes = FileAttributes.Normal;
        file.Delete();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<HyperVVmState> GetStateAsync(string vmName, CancellationToken ct)
    {
        RequireVmName(vmName);
        var result = await RunRawAsync(["-Operation", "State", "-Name", vmName], ct).ConfigureAwait(false);
        EnsureSuccess(result, "read state");

        return result.StandardOutput.Trim() switch
        {
            "Missing" => HyperVVmState.Missing,
            "Off" => HyperVVmState.Off,
            "Running" => HyperVVmState.Running,
            "Paused" => HyperVVmState.Paused,
            "Saved" => HyperVVmState.Saved,
            var other when other.Length > 0 => HyperVVmState.Transitioning,
            _ => throw new HyperVCommandException("Hyper-V returned no state."),
        };
    }

    /// <inheritdoc />
    public async Task CopyFileToGuestAsync(string vmName, string hostSourcePath, string guestDestinationPath, CancellationToken ct)
    {
        RequireVmName(vmName);
        RequireHostFilePath(hostSourcePath);
        RequireGuestPath(guestDestinationPath);

        await RunAsync(
            ["-Operation", "CopyFile", "-Name", vmName, "-SourcePath", hostSourcePath, "-DestinationPath", guestDestinationPath],
            "copy a file into the guest",
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SetGuestServiceAsync(string vmName, bool enabled, CancellationToken ct)
    {
        RequireVmName(vmName);
        List<string> args = ["-Operation", "GuestService", "-Name", vmName];
        if (enabled)
        {
            args.Add("-Enable");
        }

        await RunAsync(args, enabled ? "enable the guest service" : "disable the guest service", ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Guid?> GetVmIdAsync(string vmName, CancellationToken ct)
    {
        RequireVmName(vmName);
        var result = await RunRawAsync(["-Operation", "VmId", "-Name", vmName], ct).ConfigureAwait(false);
        EnsureSuccess(result, "read the VM id");

        var printed = result.StandardOutput.Trim();
        if (printed == "Missing")
        {
            return null;
        }

        return Guid.TryParse(printed, out var id) && id != Guid.Empty
            ? id
            : throw new HyperVCommandException("Hyper-V returned no VM id.");
    }

    /// <inheritdoc />
    public void Dispose() => _installGate.Dispose();

    private Task Simple(string operation, string vmName, CancellationToken ct)
    {
        RequireVmName(vmName);
        return RunAsync(["-Operation", operation, "-Name", vmName], operation.ToLowerInvariant(), ct);
    }

    private Task WithCheckpoint(string operation, string vmName, string checkpointName, CancellationToken ct)
    {
        RequireVmName(vmName);
        if (!HyperVNames.IsCheckpointName(checkpointName))
        {
            throw new ArgumentException("The checkpoint name is not one this provider creates.", nameof(checkpointName));
        }

        return RunAsync(["-Operation", operation, "-Name", vmName, "-CheckpointName", checkpointName], operation.ToLowerInvariant(), ct);
    }

    private async Task RunAsync(IReadOnlyList<string> scriptArguments, string what, CancellationToken ct)
    {
        var result = await RunRawAsync(scriptArguments, ct).ConfigureAwait(false);
        EnsureSuccess(result, what);
    }

    private async Task<HyperVCommandResult> RunRawAsync(IReadOnlyList<string> scriptArguments, CancellationToken ct)
    {
        var script = await EnsureScriptAsync(ct).ConfigureAwait(false);
        var arguments = new List<string>
        {
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File", script,
        };
        arguments.AddRange(scriptArguments);
        return await runner.RunAsync(arguments, ct).ConfigureAwait(false);
    }

    private async Task<string> EnsureScriptAsync(CancellationToken ct)
    {
        await _installGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(scriptDirectory);
            if (OperatingSystem.IsWindows() && new DirectoryInfo(scriptDirectory).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new HyperVCommandException("The script directory is a reparse point (junction or symbolic link); refusing to run a script from it.");
            }

            var path = Path.Combine(scriptDirectory, $"bazaar-hyperv-{HyperVScript.Hash()}.ps1");

            // Checked on every call: a script file that was changed on disk (or is a link) is replaced before it runs. The replacement is
            // written under a temporary name and moved over the target, so PowerShell never reads a half-written file.
            // Residual race: between this check and powershell.exe opening the file, a principal who can write the directory can still swap
            // it. That cannot be closed from here, so the directory must be writable only by the service account and administrators.
            if (!File.Exists(path)
                || new FileInfo(path).LinkTarget is not null
                || await File.ReadAllTextAsync(path, ct).ConfigureAwait(false) != HyperVScript.Text)
            {
                var temp = Path.Combine(scriptDirectory, $".bazaar-hyperv-{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllTextAsync(temp, HyperVScript.Text, _utf8Bom, ct).ConfigureAwait(false);
                    File.Move(temp, path, overwrite: true);
                }
                finally
                {
                    File.Delete(temp);
                }
            }

            return path;
        }
        finally
        {
            _installGate.Release();
        }
    }

    private static void EnsureSuccess(HyperVCommandResult result, string what)
    {
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput.Trim() : result.StandardError.Trim();
            throw new HyperVCommandException($"Hyper-V could not {what} (exit {result.ExitCode}): {detail}");
        }
    }

    private static void RequireVhdxPath(string path, string parameter)
    {
        // Fail closed on anything the script's own ValidatePattern would also refuse: wildcards, control characters, '..' segments, UNC.
        if (string.IsNullOrEmpty(path)
            || !Path.IsPathFullyQualified(path)
            || !path.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.Any(c => char.IsControl(c) || c is '*' or '?' or '[' or ']' or '<' or '>' or '|' or '"')
            || path.Split('\\', '/').Contains(".."))
        {
            throw new ArgumentException("The parent disk must be a full local path to a .vhdx file.", parameter);
        }
    }

    private static void RequireHostFilePath(string path)
    {
        // A plain local file: fully qualified, no wildcards, control characters, UNC or '..' segments.
        if (string.IsNullOrEmpty(path)
            || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.Any(c => char.IsControl(c) || c is '*' or '?' or '[' or ']' or '<' or '>' or '|' or '"')
            || path.Split('\\', '/').Contains(".."))
        {
            throw new ArgumentException("The host file must be a full local path.", nameof(path));
        }
    }

    private static void RequireGuestPath(string path)
    {
        // An absolute guest path: a drive path (C:\...) or a rooted POSIX path (/...), with no control characters or '..' segments.
        if (string.IsNullOrEmpty(path)
            || !(path.StartsWith('/') || (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'))
            || path.Any(char.IsControl)
            || path.Contains('"')
            || path.Split('\\', '/').Contains(".."))
        {
            throw new ArgumentException("The guest path must be an absolute Windows or Linux path.", nameof(path));
        }
    }

    private static void RequireVmName(string vmName)
    {
        if (!HyperVNames.IsVmName(vmName))
        {
            throw new ArgumentException("The VM name is not one this provider creates.", nameof(vmName));
        }
    }
}

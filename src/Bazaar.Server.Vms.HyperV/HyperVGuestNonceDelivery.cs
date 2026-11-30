using System.Text;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.HyperV;

/// <summary>Where the guest agent reads its Hello nonce from, per guest OS (<c>--nonce-file</c>, read once, doc 16).</summary>
public static class HyperVGuestNoncePaths
{
    /// <summary>The Windows guest path. The agent deletes the file after reading it.</summary>
    public const string WindowsGuestPath = @"C:\ProgramData\Bazaar\guest\nonce";

    /// <summary>The Linux guest path.</summary>
    public const string LinuxGuestPath = "/run/bazaar/nonce";

    /// <summary>The guest path for an OS.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The OS is not one this provider creates.</exception>
    public static string For(VmOs os) => os switch
    {
        VmOs.Windows => WindowsGuestPath,
        VmOs.Linux => LinuxGuestPath,
        _ => throw new ArgumentOutOfRangeException(nameof(os), os, "No nonce path is defined for this guest OS."),
    };
}

/// <summary>
/// A nonce delivery step failed. The message names only the VM and the step: never the nonce, the host path or the host's error text, which
/// is why the cause is not chained.
/// </summary>
public sealed class HyperVGuestNonceException : Exception
{
    /// <summary>Creates the exception for a VM and the step that failed.</summary>
    public HyperVGuestNonceException(string vmName, string step)
        : base($"Could not deliver the guest nonce to VM '{vmName}' (step: {step}).")
    {
    }
}

/// <summary>
/// Delivers a VM's Hello nonce into the running guest as a file (doc 16, "Guest nonce"). The nonce is written to a fresh host temp file, copied
/// into the guest with <see cref="IHyperVHost.CopyFileToGuestAsync"/>, and the host file is overwritten with zeros and deleted in every case.
/// The nonce never reaches a command line, a log or an exception.
/// </summary>
public sealed class HyperVGuestNonceDelivery(IHyperVHost host, bool allowGuestService = false)
{
    private readonly IHyperVHost _host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>
    /// <c>Copy-VMFile</c> needs the Guest Service Interface, which <c>CreateVm</c> switches off as attack-surface reduction (doc 16: the guest is
    /// hostile). Whether to switch it on for the few seconds of one copy is the operator's decision (<c>Bazaar:Vms:HyperV:AllowGuestServiceForNonce</c>,
    /// default false). Without it delivery refuses and the VM gets no guest channel.
    /// </summary>
    public bool AllowGuestService { get; } = allowGuestService;

    /// <summary>The backend this delivery belongs to.</summary>
    public static string BackendKey => VmBackendKeys.HyperV;

    /// <summary>Copies <paramref name="nonce"/> into the guest of <paramref name="vmName"/> at the OS's nonce path.</summary>
    /// <exception cref="ArgumentException">The VM name is not one this provider creates, or the nonce is empty.</exception>
    /// <exception cref="HyperVGuestNonceException">A host or copy step failed.</exception>
    public async Task DeliverAsync(string vmName, VmOs os, string nonce, CancellationToken ct)
    {
        if (!HyperVNames.IsVmName(vmName))
        {
            throw new ArgumentException("The VM name is not one this provider creates.", nameof(vmName));
        }

        if (string.IsNullOrEmpty(nonce))
        {
            throw new ArgumentException("The nonce is empty.", nameof(nonce));
        }

        var guestPath = HyperVGuestNoncePaths.For(os);
        var directory = Path.Combine(Path.GetTempPath(), "bazaar-nonce-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        var step = "create the host nonce file";
        try
        {
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            // Windows: the file sits in the per-user temp folder, whose default ACL keeps it to the user and administrators.
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(nonce);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var stream = new FileStream(file, options))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (!AllowGuestService)
            {
                step = "enable the guest service (not allowed by the operator setting)";
                throw new InvalidOperationException();
            }

            step = "enable the guest service";
            await _host.SetGuestServiceAsync(vmName, true, ct).ConfigureAwait(false);
            try
            {
                step = "copy the nonce file into the guest";
                await _host.CopyFileToGuestAsync(vmName, file, guestPath, ct).ConfigureAwait(false);
            }
            finally
            {
                // Off again whatever happened. A failure here is reported: the service must not be left on.
                await _host.SetGuestServiceAsync(vmName, false, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new HyperVGuestNonceException(vmName, step);
        }
        finally
        {
            HyperVGuestNonceFile.Scrub(file);
            TryDeleteDirectory(directory);
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory);
            }
        }
        catch (IOException)
        {
            // The scrub already removed the only file. A leftover empty folder holds no secret.
        }
    }
}

/// <summary>Overwrites and removes a host file that held a secret.</summary>
public static class HyperVGuestNonceFile
{
    /// <summary>
    /// Overwrites the file's bytes with zeros, then deletes it. A missing file is success. A file that survives the overwrite and delete
    /// is an error: the secret is still on disk.
    /// </summary>
    /// <exception cref="IOException">The file could not be removed.</exception>
    public static void Scrub(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                var length = new FileInfo(path).Length;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                if (length > 0)
                {
                    stream.Write(new byte[length]);
                }

                stream.Flush(flushToDisk: true);
            }
            catch (IOException)
            {
                // Overwrite failed. The delete below still runs, and the check after it decides.
            }
            catch (UnauthorizedAccessException)
            {
                // Same as above.
            }

            try
            {
                File.Delete(path);
            }
            catch (UnauthorizedAccessException)
            {
                // Checked below.
            }
        }

        if (File.Exists(path))
        {
            throw new IOException("A host nonce file could not be removed.");
        }
    }
}

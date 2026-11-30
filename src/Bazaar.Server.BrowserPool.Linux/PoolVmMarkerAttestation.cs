using Bazaar.Server.BrowserPool.Abstractions;

namespace Bazaar.Server.BrowserPool.Linux;

/// <summary>
/// Attests that this process runs inside the pool VM (docs/design/59 section 7: "Host placement (B) is not offered"). The pool VM
/// image carries a marker file, written when the image is built; a server host has none, so a launch on the host is refused.
/// The marker must be a regular file (not a link) that is not writable by group or others. Unreadable state fails closed.
/// </summary>
public sealed class PoolVmMarkerAttestation : IPoolVmAttestation
{
    private readonly string _path;

    /// <summary>Creates the check.</summary>
    /// <param name="markerPath">Absolute path of the marker file.</param>
    public PoolVmMarkerAttestation(string markerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markerPath);
        _path = markerPath;
    }

    /// <inheritdoc />
    public string? Problem()
    {
        try
        {
            if (!OperatingSystem.IsLinux())
            {
                return "The pool host runs on Linux inside the pool VM only.";
            }

            var info = new FileInfo(_path);
            if (!info.Exists || info.LinkTarget is not null)
            {
                return "No pool VM marker file: this process is not attested to run inside the pool VM, so no browser starts (doc 59 section 7, host placement is not offered).";
            }

            if ((info.UnixFileMode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            {
                return "The pool VM marker file is writable by group or others, so it proves nothing.";
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The pool VM marker file could not be read (" + ex.GetType().Name + ").";
        }
    }
}

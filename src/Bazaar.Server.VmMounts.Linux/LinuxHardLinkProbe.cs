using System.Runtime.InteropServices;
using Bazaar.Server.VmMounts.Abstractions;

namespace Bazaar.Server.VmMounts.Linux;

/// <summary>
/// Linux hard-link probe over <c>statx</c> with <c>AT_SYMLINK_NOFOLLOW</c>: it reads <c>stx_nlink</c> of the entry itself, so a symbolic
/// link is never followed. Answers null for a link, a file that is not regular, a missing file, a permission error or a failed call.
/// </summary>
public sealed partial class LinuxHardLinkProbe : IHardLinkProbe
{
    private const int _atFdCwd = -100;
    private const int _atSymlinkNoFollow = 0x100;
    private const uint _statxBasicStats = 0x7ff;
    private const int _statxBufferBytes = 256;
    private const uint _modeTypeMask = 0xF000;
    private const uint _modeRegular = 0x8000;

    /// <inheritdoc />
    public int? GetLinkCount(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !OperatingSystem.IsLinux())
            return null;
        try
        {
            var buffer = new byte[_statxBufferBytes];
            if (Statx(_atFdCwd, filePath, _atSymlinkNoFollow, _statxBasicStats, buffer) != 0)
                return null;
            // The statx layout is the same on every architecture: stx_nlink at 16, stx_mode at 28.
            var links = BitConverter.ToUInt32(buffer, 16);
            var mode = BitConverter.ToUInt16(buffer, 28);
            return (mode & _modeTypeMask) == _modeRegular && links <= int.MaxValue ? (int)links : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directoryFd, string path, int flags, uint mask, [Out] byte[] buffer);
}

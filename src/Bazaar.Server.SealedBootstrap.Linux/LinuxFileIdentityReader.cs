using System.Runtime.InteropServices;

namespace Bazaar.Server.SealedBootstrap;

/// <summary>
/// Linux file identity over <c>statx</c>: the device and inode from an open file (fd, <c>AT_EMPTY_PATH</c>) or from a path without
/// following a final link (<c>AT_SYMLINK_NOFOLLOW</c>). The <c>statx</c> layout is the same on every architecture.
/// </summary>
public sealed partial class LinuxFileIdentityReader : IFileIdentityReader
{
    private const int _atFdCwd = -100;
    private const int _atSymlinkNoFollow = 0x100;
    private const int _atEmptyPath = 0x1000;
    private const uint _statxBasicStats = 0x7ff;
    private const int _statxBufferBytes = 256;
    private const uint _modeTypeMask = 0xF000;
    private const uint _modeRegular = 0x8000;
    private const UnixFileMode _groupOrOtherWrite = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

    public FileIdentity? FromOpenFile(FileStream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            var handle = file.SafeFileHandle;
            var buffer = new byte[_statxBufferBytes];
            var fd = (int)handle.DangerousGetHandle();
            var result = Statx(fd, string.Empty, _atEmptyPath, _statxBasicStats, buffer);
            GC.KeepAlive(handle);
            return result == 0 ? FromStatx(buffer) : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    public FileIdentity? FromPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var buffer = new byte[_statxBufferBytes];
            return Statx(_atFdCwd, path, _atSymlinkNoFollow, _statxBasicStats, buffer) == 0 ? FromStatx(buffer) : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    public bool IsDirectoryWritableByOthers(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        // The POSIX mode is what this host reads; the guard keeps the call off Windows, where this provider is not used.
        return !OperatingSystem.IsWindows() && (File.GetUnixFileMode(directory) & _groupOrOtherWrite) != 0;
    }

    private static FileIdentity FromStatx(byte[] buffer)
    {
        var links = BitConverter.ToUInt32(buffer, 16);
        var mode = BitConverter.ToUInt16(buffer, 28);
        var inode = BitConverter.ToUInt64(buffer, 32);
        var deviceMajor = BitConverter.ToUInt32(buffer, 136);
        var deviceMinor = BitConverter.ToUInt32(buffer, 140);
        return new FileIdentity(((ulong)deviceMajor << 32) | deviceMinor, inode, links, (mode & _modeTypeMask) == _modeRegular);
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directoryFd, string path, int flags, uint mask, [Out] byte[] buffer);
}

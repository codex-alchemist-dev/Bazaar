using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bazaar.Server.SealedStorage.Linux;

/// <summary>Linux zeroer: statx for identity, open(O_NOFOLLOW) for the write handle (doc 61).</summary>
public sealed partial class LinuxFileZeroer : ISecureFileZeroer
{
    // statx layout is the same on every architecture.
    private const int _atFdCwd = -100;
    private const int _atSymlinkNoFollow = 0x100;
    private const int _atEmptyPath = 0x1000;
    private const uint _statxBasicStats = 0x7ff;
    private const int _oWriteOnly = 0x1;
    private const int _oCloseOnExec = 0x80000;

    private readonly record struct UnixIdentity(uint Mode, uint Links, ulong Inode, uint DevMajor, uint DevMinor, long Size)
    {
        public bool IsRegular => (Mode & 0xF000) == 0x8000;

        public bool SameFile(UnixIdentity other) => Inode == other.Inode && DevMajor == other.DevMajor && DevMinor == other.DevMinor;
    }

    private static int? NoFollowFlag() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => 0x20000,
        Architecture.X86 => 0x20000,
        Architecture.Arm64 => 0x8000,
        Architecture.Arm => 0x8000,
        _ => null,
    };

    private static UnixIdentity? Identity(int dirFd, string path, int flags)
    {
        var buffer = new byte[256];
        if (Statx(dirFd, path, flags, _statxBasicStats, buffer) != 0)
        {
            return null;
        }

        return new UnixIdentity(
            BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(28)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(16)),
            BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(32)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(136)),
            BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(140)),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(40)));
    }

    public WipeOutcome Zero(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsLinux())
        {
            return WipeOutcome.DeletedUnverified;
        }

        try
        {
            if (NoFollowFlag() is not { } noFollow || !BitConverter.IsLittleEndian)
            {
                return WipeOutcome.DeletedUnverified;
            }

            var before = Identity(_atFdCwd, path, _atSymlinkNoFollow);
            if (before is not { IsRegular: true } pre)
            {
                return WipeOutcome.DeletedUnverified;
            }

            var fd = Open(path, _oWriteOnly | noFollow | _oCloseOnExec);
            if (fd < 0)
            {
                // ELOOP: a link was swapped in after the check. The link is deleted by the caller; its target is never opened.
                return WipeOutcome.DeletedUnverified;
            }

            using var handle = new SafeFileHandle(fd, ownsHandle: true);
            var after = Identity(fd, string.Empty, _atEmptyPath);
            if (after is not { IsRegular: true } post || !post.SameFile(pre))
            {
                return WipeOutcome.DeletedUnverified;
            }

            if (post.Links != 1)
            {
                return WipeOutcome.DeletedShared;
            }

            using var fs = new FileStream(handle, FileAccess.Write, 1);
            ZeroWriter.Write(fs, post.Size);
            return WipeOutcome.Zeroed;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return WipeOutcome.DeletedUnverified;
        }
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int dirFd, string path, int flags, uint mask, [Out] byte[] buffer);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string path, int flags);
}

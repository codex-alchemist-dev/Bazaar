using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bazaar.Server.SealedBootstrap;

/// <summary>
/// Windows file identity over <c>GetFileInformationByHandle</c>: the volume serial number and file index from an open handle. A path is
/// opened (with the same sharing as the import) and read through that handle, so the answer is for one file.
/// </summary>
public sealed partial class WindowsFileIdentityReader : IFileIdentityReader
{
    private const uint _fileAttributeReparsePoint = 0x400;

    public FileIdentity? FromOpenFile(FileStream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            var handle = file.SafeFileHandle;
            var result = GetFileInformationByHandle(handle, out var info);
            GC.KeepAlive(handle);
            return result ? FromWindows(info) : null;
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
            // Reparse points were refused before the open; a plain open here names the same file or fails.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FromOpenFile(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Windows decides who may write a directory by its ACL, which this check does not read; the import then relies on the ACL, as before.</summary>
    public bool IsDirectoryWritableByOthers(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return false;
    }

    private static FileIdentity FromWindows(ByHandleFileInformation info) =>
        new(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow, info.NumberOfLinks, (info.FileAttributes & _fileAttributeReparsePoint) == 0);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);
}

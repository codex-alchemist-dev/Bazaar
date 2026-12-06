using System.Runtime.InteropServices;
using Bazaar.Server.VmMounts.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace Bazaar.Server.VmMounts.Windows;

/// <summary>
/// Windows hard-link probe over <c>GetFileInformationByHandle</c> (<c>nNumberOfLinks</c>). The file is opened with
/// <c>FILE_FLAG_OPEN_REPARSE_POINT</c> and no data access, so a reparse point is read as itself and never followed. Answers null for a
/// reparse point, a directory, a missing file, a permission error or a failed call.
/// </summary>
public sealed partial class WindowsHardLinkProbe : IHardLinkProbe
{
    private const uint _fileReadAttributes = 0x80;
    private const uint _shareAll = 0x7;
    private const uint _openExisting = 3;
    private const uint _openReparsePoint = 0x00200000;
    private const uint _attributeDirectory = 0x10;
    private const uint _attributeReparsePoint = 0x400;

    /// <inheritdoc />
    public int? GetLinkCount(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !OperatingSystem.IsWindows())
            return null;
        try
        {
            using var handle = CreateFile(filePath, _fileReadAttributes, _shareAll, IntPtr.Zero, _openExisting, _openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
                return null;
            if ((info.FileAttributes & (_attributeDirectory | _attributeReparsePoint)) != 0)
                return null;
            return info.NumberOfLinks <= int.MaxValue ? (int)info.NumberOfLinks : null;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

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

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);
}

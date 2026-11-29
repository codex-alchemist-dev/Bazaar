using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bazaar.Server.SealedStorage.Windows;

/// <summary>Windows zeroer: CreateFileW(FILE_FLAG_OPEN_REPARSE_POINT) and GetFileInformationByHandle (doc 61).</summary>
public sealed partial class WindowsFileZeroer : ISecureFileZeroer
{
    private const uint _genericWrite = 0x40000000;
    private const uint _fileReadAttributes = 0x80;
    private const uint _openExisting = 3;
    private const uint _flagOpenReparsePoint = 0x00200000;
    private const uint _attributeReparsePoint = 0x400;

    public WipeOutcome Zero(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!OperatingSystem.IsWindows())
        {
            return WipeOutcome.DeletedUnverified;
        }

        try
        {
            using var handle = CreateFile(path, _genericWrite | _fileReadAttributes, 0, IntPtr.Zero, _openExisting, _flagOpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
            {
                return WipeOutcome.DeletedUnverified;
            }

            if ((info.FileAttributes & _attributeReparsePoint) != 0)
            {
                return WipeOutcome.DeletedUnverified;
            }

            if (info.NumberOfLinks != 1)
            {
                return WipeOutcome.DeletedShared;
            }

            using var fs = new FileStream(handle, FileAccess.Write, 1);
            ZeroWriter.Write(fs, ((long)info.FileSizeHigh << 32) | info.FileSizeLow);
            return WipeOutcome.Zeroed;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return WipeOutcome.DeletedUnverified;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);
}

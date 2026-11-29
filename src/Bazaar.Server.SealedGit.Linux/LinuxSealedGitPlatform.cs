using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bazaar.Server.SealedGit.Linux;

/// <summary>Linux part of the sealed git module: mode 0700 folders set at creation, and the hard link count through <c>stat</c>.</summary>
[SupportedOSPlatform("linux")]
internal sealed partial class LinuxSealedGitPlatform : ISealedGitPlatform
{
    public bool SupportsUnixFileModes => true;

    public string NullDevice => "/dev/null";

    public void CreateOwnerOnly(string path) =>
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    public bool IsOwnerOnly(string path)
    {
        const UnixFileMode open = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(path) & open) == 0;
    }

    public int LinkCount(string path)
    {
        try
        {
            var buffer = new byte[512];
            if (Stat(path, buffer) != 0)
            {
                return int.MaxValue;
            }

            // struct stat: st_nlink is a 64-bit field at offset 16 on x86-64 and a 32-bit field at offset 20 on arm64; other layouts are not known.
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => (int)BitConverter.ToUInt64(buffer, 16),
                Architecture.Arm64 => (int)BitConverter.ToUInt32(buffer, 20),
                _ => int.MaxValue,
            };
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or IOException or UnauthorizedAccessException)
        {
            return int.MaxValue;
        }
    }

    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Stat(string path, [Out] byte[] buffer);
}

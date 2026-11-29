using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedPassport.Linux;

/// <summary>The Unix half of the plaintext profile folders: folders are created with mode 0700 and the mount root must grant nothing to group or others.</summary>
public sealed class LinuxSealedProfileFolderAccess : ISealedProfileFolderAccess
{
    private const UnixFileMode _groupOrOthers =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <inheritdoc />
    public void CreateOwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            throw NotUnix();
        }

        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <inheritdoc />
    public string? CheckRoot(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            throw NotUnix();
        }

        return (File.GetUnixFileMode(root) & _groupOrOthers) != 0 ? "The mount root is open to group or others." : null;
    }

    private static PlatformNotSupportedException NotUnix() => new("The Linux sealed profile folder provider does not run on Windows.");
}

/// <summary>Composition for the Linux sealed Passport folder provider.</summary>
public static class SealedPassportLinuxServiceCollectionExtensions
{
    /// <summary>Registers the Unix-mode folder provider (does not replace one already registered).</summary>
    public static IServiceCollection AddSealedPassportLinux(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISealedProfileFolderAccess, LinuxSealedProfileFolderAccess>();
        return services;
    }
}

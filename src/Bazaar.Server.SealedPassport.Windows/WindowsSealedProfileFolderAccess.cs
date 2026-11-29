using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SealedPassport.Windows;

/// <summary>The Windows half of the plaintext profile folders: an explicit owner-only DACL for created folders, and a DACL check for the mount root.</summary>
public sealed class WindowsSealedProfileFolderAccess : ISealedProfileFolderAccess
{
    /// <inheritdoc />
    public void CreateOwnerOnly(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Windows sealed profile folder provider runs only on Windows.");
        }

        CreateOwnerOnlyWindows(path);
    }

    /// <inheritdoc />
    public string? CheckRoot(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Windows sealed profile folder provider runs only on Windows.");
        }

        return RootAcl.Check(root);
    }

    [SupportedOSPlatform("windows")]
    private static void CreateOwnerOnlyWindows(string path)
    {
        if (Directory.Exists(path))
        {
            return;
        }

        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (parent is not null && !Directory.Exists(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in RootAcl.PermittedSids())
        {
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(sid), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(path).Create(security);
    }
}

/// <summary>The Windows half of the mount-root floor: the root's DACL must grant access to nobody but the service account, SYSTEM and Administrators.</summary>
internal static class RootAcl
{
    private const string _system = "S-1-5-18";
    private const string _administrators = "S-1-5-32-544";
    private const string _creatorOwner = "S-1-3-0";

    /// <summary>True when every allow rule names a permitted principal. Pure, so the rule is testable on any OS.</summary>
    public static bool IsOwnerOnly(IEnumerable<(string Sid, bool Allow)> rules, IReadOnlySet<string> permitted, out string? offender)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(permitted);
        foreach (var (sid, allow) in rules)
        {
            if (allow && !permitted.Contains(sid))
            {
                offender = sid;
                return false;
            }
        }

        offender = null;
        return true;
    }

    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<string> PermittedSids() =>
        [WindowsIdentity.GetCurrent().User!.Value, _system, _administrators];

    /// <summary>Null when the root's DACL is owner-only, else the reason it is not.</summary>
    [SupportedOSPlatform("windows")]
    public static string? Check(string root)
    {
        var security = new DirectoryInfo(root).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var permitted = new HashSet<string>(PermittedSids(), StringComparer.Ordinal) { _creatorOwner };
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Select(r => (r.IdentityReference.Value, r.AccessControlType == AccessControlType.Allow));
        if (!IsOwnerOnly(rules, permitted, out var offender))
        {
            return $"The mount root's DACL grants access to {offender}; only the service account, SYSTEM and Administrators may have it.";
        }

        return security.GetOwner(typeof(SecurityIdentifier))?.Value is { } owner && permitted.Contains(owner)
            ? null
            : "The mount root is owned by an account other than the service account, SYSTEM or Administrators.";
    }
}

/// <summary>Composition for the Windows sealed Passport folder provider.</summary>
public static class SealedPassportWindowsServiceCollectionExtensions
{
    /// <summary>Registers the DACL folder provider (does not replace one already registered).</summary>
    public static IServiceCollection AddSealedPassportWindows(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISealedProfileFolderAccess, WindowsSealedProfileFolderAccess>();
        return services;
    }
}

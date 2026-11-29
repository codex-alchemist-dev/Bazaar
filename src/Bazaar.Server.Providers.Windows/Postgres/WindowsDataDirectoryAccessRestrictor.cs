using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Bazaar.Components.ManagedPostgres;

namespace Bazaar.Server.Providers.Windows.Postgres;

/// <summary>
/// Grants full control of a cluster data directory to the current Windows account only, and removes inherited access.
/// Windows-only APIs live here, behind the component's <see cref="IDataDirectoryAccessRestrictor"/> interface.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDataDirectoryAccessRestrictor : IDataDirectoryAccessRestrictor
{
    /// <inheritdoc />
    public void RestrictToCurrentUser(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            identity.User!,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(security);
    }
}

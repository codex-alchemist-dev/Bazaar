using System.Security.AccessControl;
using System.Security.Principal;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>Access-list changes for the folders the dedicated user touches. Every grant is inheritable, so files the confined command creates carry the same access.</summary>
internal static class AclHelper
{
    private const InheritanceFlags _inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    /// <summary>Grants modify (read, write, delete) to each SID.</summary>
    internal static void GrantModify(string directory, params SecurityIdentifier[] sids) =>
        Grant(directory, FileSystemRights.Modify | FileSystemRights.Synchronize, sids);

    /// <summary>Grants read and execute to each SID.</summary>
    internal static void GrantRead(string directory, params SecurityIdentifier[] sids) =>
        Grant(directory, FileSystemRights.ReadAndExecute, sids);

    /// <summary>Removes every access rule the given SIDs hold on the folder (and so on what inherits it).</summary>
    internal static void Revoke(string directory, params SecurityIdentifier[] sids)
    {
        var info = new DirectoryInfo(directory);
        if (!info.Exists)
        {
            return;
        }

        var security = info.GetAccessControl();
        foreach (var sid in sids)
        {
            security.PurgeAccessRules(sid);
        }

        info.SetAccessControl(security);
    }

    /// <summary>
    /// Drops every inherited rule (so Users, Authenticated Users and Everyone from a parent do not apply) and leaves only full control for
    /// the server's account, the local administrators and the given SIDs. SYSTEM is left out on purpose: it is one of the restricting SIDs, so granting it would let the restricted token write there. A directory the restricted token must not write to is made this way.
    /// </summary>
    internal static void Protect(string directory, params SecurityIdentifier[] keep)
    {
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(rule);
        }

        using var me = WindowsIdentity.GetCurrent();
        var owners = new List<SecurityIdentifier> { me.User!, new(WellKnownSidType.BuiltinAdministratorsSid, null) };
        owners.AddRange(keep);
        foreach (var sid in owners)
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, _inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        info.SetAccessControl(security);
    }

    private static void Grant(string directory, FileSystemRights rights, SecurityIdentifier[] sids)
    {
        var info = new DirectoryInfo(directory);
        var security = info.GetAccessControl();
        foreach (var sid in sids)
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, rights, _inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        info.SetAccessControl(security);
    }
}

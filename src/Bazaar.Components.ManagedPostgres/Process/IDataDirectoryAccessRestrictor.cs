namespace Bazaar.Components.ManagedPostgres;

/// <summary>
/// Restricts a cluster data directory to the current operating-system user. The Windows implementation (an ACL that grants only the
/// current account) lives in Bazaar.Server.Providers.Windows. The controller refuses to start on Windows without one.
/// </summary>
public interface IDataDirectoryAccessRestrictor
{
    /// <summary>Restricts <paramref name="path"/> to the current user. Throws when Windows refuses.</summary>
    void RestrictToCurrentUser(string path);
}

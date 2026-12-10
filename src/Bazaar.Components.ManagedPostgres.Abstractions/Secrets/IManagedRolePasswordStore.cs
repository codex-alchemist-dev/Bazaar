namespace Bazaar.Components.ManagedPostgres.Secrets;

/// <summary>
/// Holds the password of the managed cluster's application role (doc 42 section 6.4 and 6.8): the least-privilege login the serving host
/// connects as, as distinct from the owner role (the cluster superuser) that migrations and cluster maintenance use. Where no store is
/// registered or usable (a development host with the data volume opt-out has no KEK) the host keeps connecting as the owner role.
/// </summary>
public interface IManagedRolePasswordStore
{
    /// <summary>True when this host can seal and open the password (it has a KEK). False means the application role is not used here.</summary>
    bool IsUsable { get; }

    /// <summary>Returns the stored password, or null when none has been saved.</summary>
    Task<string?> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Saves the password.</summary>
    Task SaveAsync(string password, CancellationToken cancellationToken);
}

namespace Bazaar.Components.ManagedPostgres.Secrets;

/// <summary>
/// Holds the managed cluster's superuser password between restarts. initdb runs once, then every later start needs the
/// password to connect. Managed mode refuses to start without one.
/// </summary>
public interface IManagedPasswordStore
{
    /// <summary>Returns the stored password, or null when none has been saved.</summary>
    Task<string?> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Saves the password. Called before initdb runs, so a failed initdb can be retried with the same password.</summary>
    Task SaveAsync(string password, CancellationToken cancellationToken);

    /// <summary>
    /// Which store wins when several are registered: the highest value. The machine-keyed and DPAPI stores keep the default 0. A store sealed under
    /// the identity KEK (doc 42 section 6.8) returns more, so the choice does not depend on registration order. A negative value means "not usable here".
    /// </summary>
    int Priority => 0;
}

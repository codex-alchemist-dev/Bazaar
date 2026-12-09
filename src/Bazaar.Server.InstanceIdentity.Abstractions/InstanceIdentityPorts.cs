namespace Bazaar.Server.InstanceIdentity;

/// <summary>
/// Reads the instance id (docs/design/48 section 12, PROPOSED): the one UUIDv7 generated at setup and stored in
/// <c>privacy_settings.instance_id</c>. It never changes. Read-only, so a consumer such as the data-subject export can name the instance
/// without being able to mint or replace it.
/// </summary>
public interface IInstanceIdSource
{
    /// <summary>
    /// The instance id, or null when none has been created yet. Throws when the store cannot be reached, so a caller fails closed and
    /// never invents an id.
    /// </summary>
    Task<string?> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>Creates the instance id once. Used by the setup step and the startup service, never by a request path.</summary>
public interface IInstanceIdProvisioner
{
    /// <summary>
    /// Creates the single instance row with a new UUIDv7 when none exists and returns the stored id. Idempotent and race-safe: a
    /// concurrent or repeated call returns the id that is already stored and changes nothing. Throws when the store cannot be reached.
    /// </summary>
    Task<string> EnsureAsync(CancellationToken cancellationToken = default);
}

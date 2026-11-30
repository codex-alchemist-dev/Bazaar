namespace Bazaar.Server.Components.Remote;

/// <summary>
/// Told after a device was revoked, so a live connection of that device ends at once (doc 32 section 5: "Revocation is immediate:
/// live sockets close 4403"). The remote module only announces the revocation; the wire module's observer closes the sockets, so
/// this module never references the wire kernel's connection types.
/// </summary>
public interface IDeviceRevocationObserver
{
    /// <summary>A device was revoked. Must not throw for an unknown or already closed device; a failure here never undoes the revocation.</summary>
    ValueTask DeviceRevokedAsync(Guid deviceId, CancellationToken cancellationToken = default);
}

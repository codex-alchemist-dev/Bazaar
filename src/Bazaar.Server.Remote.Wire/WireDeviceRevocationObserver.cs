using Bazaar.Contracts.Wire;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Remote.Wire;

/// <summary>
/// Closes the live sockets of a device the moment it is revoked (doc 32 section 5: close 4403). A process with no wire kernel (the server
/// TUI revokes without serving sockets) has no directory and closes nothing.
/// </summary>
public sealed class WireDeviceRevocationObserver(IWireConnectionDirectory? connections = null) : IDeviceRevocationObserver
{
    public async ValueTask DeviceRevokedAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        if (connections is null) return;
        var id = deviceId.ToString("D");
        foreach (var connection in connections.Connections.Where(c => string.Equals(c.DeviceId, id, StringComparison.Ordinal)).ToArray())
        {
            await connection.CloseAsync(WireCloseCodes.Revoked, "device revoked").ConfigureAwait(false);
        }
    }
}

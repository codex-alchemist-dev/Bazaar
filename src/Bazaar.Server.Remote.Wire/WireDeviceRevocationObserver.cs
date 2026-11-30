using Bazaar.Contracts.Wire;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.Wire.Connection;

namespace Bazaar.Server.Remote.Wire;

/// <summary>Closes the live sockets of a device the moment it is revoked (doc 32 section 5: close 4403).</summary>
public sealed class WireDeviceRevocationObserver(IWireConnectionDirectory connections) : IDeviceRevocationObserver
{
    public async ValueTask DeviceRevokedAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var id = deviceId.ToString("D");
        foreach (var connection in connections.Connections.Where(c => string.Equals(c.DeviceId, id, StringComparison.Ordinal)).ToArray())
        {
            await connection.CloseAsync(WireCloseCodes.Revoked, "device revoked").ConfigureAwait(false);
        }
    }
}

using System.Text.Json;
using Cdax.Settings;

namespace Bazaar.Server.VmTransport.HyperVSocket;

/// <summary>
/// Reads the Hyper-V service GUID setting (<see cref="VmTransportSettings.ServiceGuid"/>) from the settings store for the Hyper-V socket
/// provider. A store failure propagates to the listener, which does not cache a default on it.
/// </summary>
public sealed class SettingStoreServiceGuidSource(ISettingStore settings) : IHyperVServiceGuidSource
{
    /// <inheritdoc />
    public async ValueTask<JsonElement?> ReadAsync(CancellationToken ct)
    {
        var value = await settings.GetAsync(VmTransportSettings.ServiceGuid, cancellationToken: ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(value);
    }
}

namespace Bazaar.Server.Components.Remote;

/// <summary>Tells the revocation observers a device is revoked (doc 32 section 5).</summary>
internal static class DeviceRevocationNotifier
{
    /// <summary>The revocation is already stored and audited, so an observer failure is swallowed and never reaches the caller.</summary>
    public static async Task NotifyAsync(IReadOnlyList<IDeviceRevocationObserver> observers, Guid deviceId)
    {
        foreach (var observer in observers)
        {
            try
            {
                await observer.DeviceRevokedAsync(deviceId, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The revocation stands whatever an observer does.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}

namespace Bazaar.Client.Push.UnifiedPush;

/// <summary>
/// The device's UnifiedPush distributor. The Android head implements it with the UnifiedPush connector. A null result means no
/// distributor is registered on the device. A self-hosted ntfy server is one distributor, not a separate provider.
/// </summary>
public interface IUnifiedPushDistributor
{
    /// <summary>Returns the push endpoint URL the distributor issued for this device, or null when no distributor is registered.</summary>
    Task<string?> GetEndpointAsync(CancellationToken ct);
}

using Bazaar.Client.Approvals;
using Bazaar.DeviceApproval;

namespace Bazaar.Client.DeviceApproval;

/// <summary>Opens the enrolled key for one signature and disposes it after. A missing key is a refusal, never a new key.</summary>
internal sealed class EnrolledKeyDeviceSigner(IDeviceApprovalPlatform platform, string keyName, string deviceId) : IDeviceApprovalSigner
{
    public string DeviceId { get; } = deviceId;

    public async ValueTask<byte[]> SignAsync(ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken)
    {
        if (!platform.HasEnrolledKey(keyName))
        {
            throw new InvalidOperationException("The approval key is not enrolled on this device.");
        }

        var signer = platform.OpenSigner(keyName);
        try
        {
            return await new DesktopDeviceApprovalSigner(DeviceId, signer).SignAsync(canonicalPayload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            (signer as IDisposable)?.Dispose();
        }
    }
}

using Bazaar.Client.Approvals;
using Bazaar.Client.GitGui.Merge;
using Bazaar.Client.Mobile;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.PullRequests;
using Bazaar.Contracts.Modules;

namespace Bazaar.Client.Windows;

/// <summary>
/// Registers the owner action gate the pull-requests pane uses for a signed merge (doc 52, Merge identity; doc 32 section 5a.1).
/// The gate is <see cref="OwnerMergeGate"/> over the Windows biometric and the enrolled approval key. The key is opened on each
/// signature, so a key enrolled while the app runs is picked up, and a missing key refuses the signature instead of creating one.
/// </summary>
public static class OwnerActionGateComposition
{
    /// <summary>
    /// Injects <see cref="IOwnerActionGate"/> when this platform can approve, a person is signed in and the sign-in handoff gave a
    /// device id. Otherwise it adds nothing and the pane keeps refusing every merge.
    /// </summary>
    /// <remarks>
    /// The settings are the desktop pane's policy (<c>MergeFromFolded</c> off), so the gate refuses until the owner decides that the
    /// desktop merges through this pane. The merge card in GitGui keeps its own path meanwhile.
    /// </remarks>
    public static PaneModuleContext WithOwnerActionGate(
        this PaneModuleContext context,
        IDeviceApprovalPlatform? platform,
        IOwnerMergeIdentity? identity,
        Guid? deviceId,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (platform is null || identity is null || deviceId is null || deviceId.Value == Guid.Empty)
        {
            return context;
        }

        var signer = new EnrolledKeySigner(platform, DeviceApprovalComposition.ApprovalKeyName, deviceId.Value.ToString("D"));
        var gate = new OwnerMergeGate(
            new DesktopBiometricPrompt(platform.Presence),
            signer,
            identity.HumanId,
            new AndroidSettings { MergeFromFolded = false },
            clock: clock);
        return context.With<IOwnerActionGate>(gate);
    }

    /// <summary>Opens the enrolled key for one signature and disposes it after. A missing key is a refusal, never a new key.</summary>
    private sealed class EnrolledKeySigner(IDeviceApprovalPlatform platform, string keyName, string deviceId) : IDeviceApprovalSigner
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
}

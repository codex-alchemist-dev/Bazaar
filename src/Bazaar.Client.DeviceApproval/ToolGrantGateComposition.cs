using Bazaar.Client.Approvals;
using Bazaar.Client.GitGui.Merge;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.TalentPool;

namespace Bazaar.Client.DeviceApproval;

/// <summary>
/// Registers the <see cref="ToolGrantGate"/> the tool-grant cards sign with (docs/design/25; doc 32 section 5a). It is the same
/// presence check and enrolled approval key as the merge button, opened on each signature.
/// </summary>
public static class ToolGrantGateComposition
{
    /// <summary>
    /// Injects the gate when this platform can approve, a person is signed in and the sign-in handoff gave a device id. Otherwise it
    /// adds nothing and a hire's grant card stays unsigned.
    /// </summary>
    public static PaneModuleContext WithToolGrantGate(
        this PaneModuleContext context,
        IDeviceApprovalPlatform? platform,
        IOwnerMergeIdentity? identity,
        Guid? deviceId,
        IToolGrantSender sender,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sender);
        if (platform is null || identity is null || deviceId is null || deviceId.Value == Guid.Empty)
        {
            return context;
        }

        var signer = new EnrolledKeyDeviceSigner(platform, DeviceApprovalComposition.ApprovalKeyName, deviceId.Value.ToString("D"));
        return context.With(new ToolGrantGate(new DesktopBiometricPrompt(platform.Presence), signer, sender, identity.HumanId, clock));
    }
}

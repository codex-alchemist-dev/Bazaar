using Bazaar.Client.Approvals;
using Bazaar.Client.GitGui.Merge;
using Bazaar.Client.Panes.Abstractions;
using Bazaar.Client.Skills;

namespace Bazaar.Client.DeviceApproval;

/// <summary>
/// Registers the <see cref="SkillApprovalGate"/> the Skills pane signs with (doc 99 section 3.8; doc 32 section 5a). It is the same presence
/// check and enrolled approval key as the merge button and the tool-grant card, opened on each signature.
/// </summary>
public static class SkillApprovalGateComposition
{
    /// <summary>
    /// Injects the gate when this platform can approve, a person is signed in and the sign-in handoff gave a device id. Otherwise it adds
    /// nothing and the Skills pane says approval must be signed on a device that can.
    /// </summary>
    public static PaneModuleContext WithSkillApprovalGate(
        this PaneModuleContext context,
        IDeviceApprovalPlatform? platform,
        IOwnerMergeIdentity? identity,
        Guid? deviceId,
        ISkillsPort skills,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(skills);
        if (platform is null || identity is null || deviceId is null || deviceId.Value == Guid.Empty)
        {
            return context;
        }

        var signer = new EnrolledKeyDeviceSigner(platform, DeviceApprovalComposition.ApprovalKeyName, deviceId.Value.ToString("D"));
        return context.With(new SkillApprovalGate(new DesktopBiometricPrompt(platform.Presence), signer, skills, identity.HumanId, clock));
    }
}

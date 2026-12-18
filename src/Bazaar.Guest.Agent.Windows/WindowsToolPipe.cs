using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Bazaar.Guest.Agent.Windows;

/// <summary>
/// The Windows guest's tools pipe for the in-VM <c>bazaar</c> command (doc 17 "In-VM bazaar command", Windows guest). The ACL allows only
/// this process's user SID (never the Administrators group that owns an elevated token) and denies the Network SID, so a network logon cannot
/// open it. The runtime's own <see cref="PipeOptions.CurrentUserOnly"/> grants the token owner and does neither, so it is not used here.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsToolPipe
{
    /// <summary>
    /// Creates one server instance of <paramref name="name"/>. With <paramref name="firstInstance"/> the call fails when any process already
    /// holds the name, so the agent never joins a pipe someone else created.
    /// </summary>
    public static NamedPipeServerStream Create(string name, bool firstInstance)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetOwner(identity.Owner!);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl,
            AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None), 0, 0, security);
    }
}

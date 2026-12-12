using Bazaar.Server.VmMounts.Abstractions;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>
/// The coding harness's work share layout over the VM mounts' own (doc 16 "Process guest"). A host that does not run the coding harness registers no
/// <see cref="HostWorkShareLayout"/>, yet its process guests (a What If sandbox, doc 26) still need the share the mounts module names for an id. Both answer from
/// the same source on a host that has both, so the harness's layout is used when it exists and this one only when it does not.
/// </summary>
internal sealed class VmMountsWorkShareLayout(IWorkShareLayout mounts) : HostWorkShareLayout
{
    /// <inheritdoc />
    public string GetWorktreeRoot(string agentId) => mounts.WorkShareRoot(Guid.Parse(agentId));

    /// <inheritdoc />
    public string GetPassportFolder(string agentId) => mounts.PassportFolder(Guid.Parse(agentId));

    /// <summary>The harness layout when the host has one, otherwise the mounts' layout, otherwise null.</summary>
    public static HostWorkShareLayout? Resolve(IServiceProvider sp) =>
        sp.GetService(typeof(HostWorkShareLayout)) as HostWorkShareLayout
        ?? (sp.GetService(typeof(IWorkShareLayout)) is IWorkShareLayout mounts ? new VmMountsWorkShareLayout(mounts) : null);
}

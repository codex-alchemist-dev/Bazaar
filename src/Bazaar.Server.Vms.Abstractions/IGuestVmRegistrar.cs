namespace Bazaar.Server.Vms.Abstractions;

/// <summary>
/// Records a Linux VM row for a guest that a transport provider supplies without a VM backend (doc 16 "Process guest", "Rows for the process
/// guest"). Nothing is created or started on any hypervisor: the row only says "this agent has a Linux guest with this name", Running, so
/// the guest channel registrar and the mount store accept the guest's Hello. A host with a real VM backend never needs this.
/// </summary>
public interface IGuestVmRegistrar
{
    /// <summary>
    /// Ensures the agent has one live Linux VM row recorded as Running with the given backend reference, and returns it. Idempotent: an agent that
    /// already has a live Linux VM gets that VM back unchanged. The row hangs off a retired placeholder golden image, so provisioning on a host
    /// that later gains a backend never picks it as a base image.
    /// </summary>
    /// <param name="agentId">The agent.</param>
    /// <param name="backendRef">The guest's name; the guest's Hello must carry it. 1 to 256 characters.</param>
    /// <param name="ct">Cancellation.</param>
    Task<AgentVmInfo> EnsureRunningLinuxVmAsync(Guid agentId, string backendRef, CancellationToken ct);

    /// <summary>
    /// Retires a row this registrar recorded (doc 16 "Sandbox rows for the process guest"). Idempotent: an unknown or retired VM succeeds. No backend is
    /// asked to do anything.
    /// </summary>
    /// <param name="vmId">The VM's id.</param>
    /// <param name="ct">Cancellation.</param>
    Task RetireAsync(Guid vmId, CancellationToken ct);
}

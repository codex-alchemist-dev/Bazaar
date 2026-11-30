namespace Bazaar.Server.Vms.Abstractions;

/// <summary>Why one VM of an agent's pair could not be provisioned.</summary>
public enum VmProvisionFailureReason
{
    /// <summary>No golden image in the Ready state exists for the OS. Nothing was created.</summary>
    NoGoldenImage,

    /// <summary>No VM backend is configured on this install, so no VM can be created. Nothing was created.</summary>
    NoBackend,

    /// <summary>The lifecycle service refused to create the VM. Nothing was created.</summary>
    Refused,

    /// <summary>The backend failed while creating the VM. The row is back in the Absent state.</summary>
    BackendFailed,
}

/// <summary>One VM of the pair that was not provisioned.</summary>
/// <param name="Os">The guest OS that failed.</param>
/// <param name="Reason">Why.</param>
/// <param name="Message">A human-readable detail for logs and the operator. Never contains secrets.</param>
public sealed record VmProvisionFailure(VmGuestOs Os, VmProvisionFailureReason Reason, string Message);

/// <summary>
/// The outcome of provisioning an agent's VM pair. <see cref="Vms"/> holds every non-retired VM the agent has afterwards, including
/// ones that existed before the call; <see cref="Failures"/> names each OS that could not be provisioned.
/// </summary>
/// <param name="Vms">The agent's VMs after the call.</param>
/// <param name="Failures">The OS entries that failed. Empty when the pair is complete.</param>
public sealed record AgentEnvironmentProvisioningResult(IReadOnlyList<AgentVmInfo> Vms, IReadOnlyList<VmProvisionFailure> Failures)
{
    /// <summary>True when no OS failed.</summary>
    public bool Complete => Failures.Count == 0;
}

/// <summary>
/// Gives a newly hired agent its two VMs (doc 16): one Windows and one Linux, headless unless the operator's <c>vm.headed_vm</c>
/// setting names one of them. Other modules (the hire flow) depend on this port only; the VM module implements it.
/// </summary>
public interface IAgentEnvironmentProvisioner
{
    /// <summary>
    /// Creates the agent's missing VMs, one per OS. It is idempotent: an OS for which the agent already has a non-retired VM is skipped.
    /// A failure for one OS does not stop the other; every failure is in the result. Only cancellation and store failures throw.
    /// </summary>
    Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct);
}

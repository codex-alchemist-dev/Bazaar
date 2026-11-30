using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>
/// The provisioner on an install with no VM backend: it creates nothing and reports both OS entries as <see cref="VmProvisionFailureReason.NoBackend"/>,
/// so a hire can log that the agent has no VMs instead of failing.
/// </summary>
public sealed class NoBackendEnvironmentProvisioner : IAgentEnvironmentProvisioner
{
    /// <inheritdoc />
    public Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult(new AgentEnvironmentProvisioningResult(
            [],
            [
                new VmProvisionFailure(VmGuestOs.Windows, VmProvisionFailureReason.NoBackend, "No VM backend is configured."),
                new VmProvisionFailure(VmGuestOs.Linux, VmProvisionFailureReason.NoBackend, "No VM backend is configured."),
            ]));
}

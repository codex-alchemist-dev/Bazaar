using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// Wraps the VM module's provisioner: the rows are created by it exactly as before, then the agent is handed to the convergence worker so
/// the VMs start and get their workspace without the hire waiting for a boot. With no VM backend the inner provisioner already reports
/// <see cref="VmProvisionFailureReason.NoBackend"/> and creates nothing; the agent is not queued then.
/// </summary>
public sealed class ConvergingEnvironmentProvisioner(IAgentEnvironmentProvisioner inner, EnvironmentConvergenceWaitlist waitlist) : IAgentEnvironmentProvisioner
{
    /// <inheritdoc />
    public async Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct)
    {
        var result = await inner.ProvisionPairAsync(agentId, ct).ConfigureAwait(false);
        if (result.Vms.Count > 0)
            await waitlist.EnqueueAsync(agentId, ct).ConfigureAwait(false);
        return result;
    }
}

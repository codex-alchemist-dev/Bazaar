using Bazaar.Server.Vms.Abstractions;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>
/// Wraps the VM module's provisioner on a host with no VM backend (doc 16 "Rows for the process guest"): when the inner provisioner reports
/// <see cref="VmProvisionFailureReason.NoBackend"/> for Linux, the agent's Linux row is recorded through <see cref="IGuestVmRegistrar"/> and the
/// guest host starts the agent's process guest for it. The Windows entry keeps failing with NoBackend: a process guest is Linux only. A host
/// with a backend never reaches the registrar.
/// </summary>
public sealed class ProcessGuestProvisioner(IAgentEnvironmentProvisioner inner, IGuestVmRegistrar registrar) : IAgentEnvironmentProvisioner
{
    /// <summary>The guest name of an agent's process guest; the guest's Hello carries it.</summary>
    public static string GuestName(Guid agentId) => ProcessGuestNames.Prefix + agentId.ToString("N");

    /// <inheritdoc />
    public async Task<AgentEnvironmentProvisioningResult> ProvisionPairAsync(Guid agentId, CancellationToken ct)
    {
        var result = await inner.ProvisionPairAsync(agentId, ct).ConfigureAwait(false);
        if (!result.Failures.Any(f => f.Os == VmGuestOs.Linux && f.Reason == VmProvisionFailureReason.NoBackend)
            || result.Vms.Any(v => v.Os == VmGuestOs.Linux))
            return result;

        var vm = await registrar.EnsureRunningLinuxVmAsync(agentId, GuestName(agentId), ct).ConfigureAwait(false);
        return new AgentEnvironmentProvisioningResult(
            [.. result.Vms, vm],
            [.. result.Failures.Where(f => !(f.Os == VmGuestOs.Linux && f.Reason == VmProvisionFailureReason.NoBackend))]);
    }
}

/// <summary>Naming shared by the provisioner and the guest host's discovery.</summary>
internal static class ProcessGuestNames
{
    /// <summary>Prefix of the backend reference of every row this provider records.</summary>
    public const string Prefix = "process-guest-";
}

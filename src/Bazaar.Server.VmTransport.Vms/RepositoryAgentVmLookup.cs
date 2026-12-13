using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.VmTransport.Vms;

/// <summary>
/// <see cref="IAgentVmLookup"/> over the Vms environment reader. A VM is retired when its state is <see cref="VmState.Retired"/>; the VM name is
/// the backend ref. The record carries no guest interface, so none is reported.
/// </summary>
public sealed class RepositoryAgentVmLookup(IEnvironmentVmReader reader) : IAgentVmLookup
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct)
    {
        var records = await reader.ListVmsForAgentAsync(agentId, ct).ConfigureAwait(false);
        return [.. records.Where(r => r.Os is VmOs.Windows or VmOs.Linux).Select(r => new AgentVmInfo(
            r.Id,
            r.Os == VmOs.Windows ? GuestOs.Windows : GuestOs.Linux,
            r.BackendRef,
            r.State == VmState.Retired,
            r.GuestInterface))];
    }
}

/// <summary>The open targets when the guest nonce ledger or the Vms repository is not composed: no VM is a target, so the opener opens nothing.</summary>
public sealed class NoGuestOpenTargets : IGuestOpenTargets
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<GuestOpenTarget>> ListRunningAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<GuestOpenTarget>>([]);

    /// <inheritdoc />
    public ValueTask<GuestOpenTarget?> GetAsync(Guid vmId, CancellationToken ct) => ValueTask.FromResult<GuestOpenTarget?>(null);
}

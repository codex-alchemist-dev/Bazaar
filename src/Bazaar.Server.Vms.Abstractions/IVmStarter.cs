namespace Bazaar.Server.Vms.Abstractions;

/// <summary>
/// Starts one VM (doc 16 "Lifecycle"). It goes through the VM module's lifecycle service, so the transition table, the per-VM lock, the
/// containment check and every start guard (egress, doc 16 WP9) apply; a refusal is a result, a backend failure is an exception. It
/// is separate from <see cref="IVmControl"/> so a module that may only save or stop VMs never gains the power to start one.
/// </summary>
public interface IVmStarter
{
    /// <summary>Starts a Stopped or Saved VM. Starting a VM that is already Running is a refusal (<see cref="VmControlOutcome.NotAllowedInState"/>), not a failure.</summary>
    Task<VmControlResult> StartAsync(Guid vmId, CancellationToken ct);
}

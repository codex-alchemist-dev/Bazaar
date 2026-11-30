namespace Bazaar.Server.Vms.Abstractions;

/// <summary>
/// The VM about to start, or just started, as the lifecycle service sees it (doc 16 "Guest link" and "Egress (WP9)"). Plain values only, so a
/// module that takes part in a start needs no reference to the VM module itself.
/// </summary>
/// <param name="VmId">The environment VM id (<c>environment_vm.id</c>).</param>
/// <param name="AgentId">The owning agent.</param>
/// <param name="BackendRef">The backend's own name for the VM (for example <c>bazaar-&lt;32 hex&gt;</c>).</param>
/// <param name="Backend">The VM backend key the VM is stored with (<c>hyperv</c>, <c>kvm</c>, <c>windows-sandbox</c>), or null for a legacy row.</param>
/// <param name="Os">The guest OS.</param>
public sealed record VmStartContext(Guid VmId, Guid AgentId, string BackendRef, string? Backend, VmGuestOs Os);

/// <summary>
/// Asked before a VM starts. A guard that says no stops the start: the backend is not called and the recorded state stays as it was. An
/// implementation must fail closed: when it cannot tell, it throws, and the VM stays down. The egress guard (doc 16 WP9) is one.
/// </summary>
public interface IVmStartGuard
{
    /// <summary>Null to allow the start, otherwise a short reason that is safe to show (no secrets, no host paths).</summary>
    ValueTask<string?> CheckAsync(VmStartContext vm, CancellationToken ct);
}

/// <summary>
/// Told after a VM has started and the running state is recorded. It is a courtesy hook, not a gate: the lifecycle service ignores a failure
/// (other than cancellation), so an implementation reports its own failures. The guest link (doc 16 "Guest nonce") is one: it issues the guest's
/// nonce and delivers it.
/// </summary>
public interface IVmStartedObserver
{
    /// <summary>Called once per successful start.</summary>
    ValueTask OnStartedAsync(VmStartContext vm, CancellationToken ct);
}

/// <summary>
/// Says that a backend's VMs cannot reach any network by construction, so there is nothing for the egress enforcer to filter (doc 16 "Egress
/// start guard"). A backend that cannot say so truthfully registers none, and its VMs start only after the egress policy is in force for them.
/// Registered by the backend's own module, one per backend key.
/// </summary>
public interface IVmNetworkIsolation
{
    /// <summary>The VM backend key this answers for (<c>hyperv</c>, <c>kvm</c>, <c>windows-sandbox</c>).</summary>
    string BackendKey { get; }

    /// <summary>
    /// True only when this VM has no network path at all: the backend defines it with no network adapter, or with networking disabled, and
    /// the operator cannot add one. A guess or a default is not enough: a wrong true lets a VM start with open egress.
    /// </summary>
    ValueTask<bool> IsIsolatedByConstructionAsync(VmStartContext vm, CancellationToken ct);
}

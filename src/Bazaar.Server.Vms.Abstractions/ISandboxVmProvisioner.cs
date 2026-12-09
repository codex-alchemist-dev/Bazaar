namespace Bazaar.Server.Vms.Abstractions;

/// <summary>What a caller asks for: one sandbox VM for one guest OS (docs/design/16, "Sandbox VM port").</summary>
/// <param name="SandboxId">A fresh id that names no agent. It keys the VM in the VM record, the guest channel directory and the egress policy.</param>
/// <param name="Os">The guest OS.</param>
public sealed record SandboxVmRequest(Guid SandboxId, VmGuestOs Os);

/// <summary>A sandbox VM that is running. It has no secrets, no mounts and no allowed egress by construction of the port.</summary>
/// <param name="VmId">The VM's id (<c>environment_vm.id</c>).</param>
/// <param name="SandboxId">The sandbox id the VM was provisioned for.</param>
/// <param name="Os">The guest OS.</param>
public sealed record SandboxVmInfo(Guid VmId, Guid SandboxId, VmGuestOs Os);

/// <summary>The outcome of provisioning: a running VM, or the reason there is none. Exactly one of the two is set.</summary>
public sealed record SandboxVmResult(SandboxVmInfo? Vm, VmProvisionFailure? Failure)
{
    /// <summary>True when a running VM is returned.</summary>
    public bool Succeeded => Vm is not null;

    /// <summary>A running VM.</summary>
    public static SandboxVmResult Success(SandboxVmInfo vm) => new(vm, null);

    /// <summary>A failure; nothing is left running.</summary>
    public static SandboxVmResult Fail(VmProvisionFailure failure) => new(null, failure);
}

/// <summary>
/// Gives a caller a VM that holds no secrets, reaches no network and mounts nothing of the company (docs/design/16, "Sandbox VM port";
/// PROPOSED). What If and Playtest depend on this port only.
/// </summary>
public interface ISandboxVmProvisioner
{
    /// <summary>
    /// Creates and starts a VM for the sandbox id, or returns the running one it already has for that OS (idempotent). A failed create or a
    /// refused start leaves nothing running. Only cancellation and store failures throw.
    /// </summary>
    Task<SandboxVmResult> ProvisionAsync(SandboxVmRequest request, CancellationToken ct);

    /// <summary>Stops and retires the VM. Idempotent: an unknown or already retired VM succeeds. A backend failure throws.</summary>
    Task RetireAsync(Guid vmId, CancellationToken ct);
}

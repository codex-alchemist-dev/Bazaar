using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>
/// A VM as the backend sees it. <see cref="VmId"/> is the environment id (<c>environment_vm.id</c>); <see cref="BackendRef"/>
/// is the backend's own handle, stored in <c>environment_vm.backend_ref</c>. <see cref="Backend"/> is the backend key
/// (<see cref="VmBackendKeys"/>) that the router uses to pick the backend; null means the handle cannot be routed.
/// </summary>
/// <param name="GuestInterface">KVM: the host-only tap NIC of the VM (<c>environment_vm.guest_interface</c>); null for other backends.</param>
public sealed record VmHandle(Guid VmId, string BackendRef, string? Backend = null, string? GuestInterface = null);

/// <summary>A golden image version that a child disk is created from (<c>golden_image.id</c>).</summary>
public readonly record struct ImageVersionId(Guid Value);

/// <summary>A checkpoint the backend created for a VM (<c>environment_checkpoint.id</c>).</summary>
public readonly record struct CheckpointId(Guid Value);

/// <summary>
/// Sizing and OS of a new child VM, from the <c>vm.windows.*</c> or <c>vm.linux.*</c> settings. <see cref="Backend"/> names the
/// backend key to create it on; null means the router's default (<c>Bazaar:Vms:DefaultBackend</c>). <see cref="Headed"/> asks for a fully
/// headed VM (setting <c>vm.headed_vm</c>, doc 16); it is false (headless) by default. No backend acts on it yet: every backend still
/// creates a headless VM, and the flag is not stored in <c>environment_vm</c>.
/// </summary>
/// <param name="AgentId">The agent the VM belongs to. Backends that need a per-agent resource (the KVM bridge) read it; null for an unassigned spec.</param>
public sealed record VmSpec(VmOs Os, int Vcpu, int MemoryMb, int DiskCapGb, string? Backend = null, bool Headed = false, Guid? AgentId = null);

/// <summary>How a running VM is stopped: a guest shutdown, or a power cut.</summary>
public enum StopMode
{
    Graceful,
    Force,
}

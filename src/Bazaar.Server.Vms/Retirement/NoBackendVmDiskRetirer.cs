using Bazaar.Contracts.Soul;
using Bazaar.Server.Souls.Retirement;

namespace Bazaar.Server.Vms.Retirement;

/// <summary>
/// <see cref="IVmDiskRetirer"/> for a host with no VM backend (no <see cref="Lifecycle.VmLifecycleService"/>). Every step fails with a
/// reason, never claiming a disk was removed, so a retirement reports the VM steps as failed and a later run can finish them once a
/// backend is configured.
/// </summary>
public sealed class NoBackendVmDiskRetirer : IVmDiskRetirer
{
    private static InvalidOperationException NoBackend() => new("No VM backend is configured, so the VM disk step cannot run.");

    /// <inheritdoc />
    public Task<RetirementStepStatus> StopAsync(VmChildDisk disk, CancellationToken cancellationToken) => Task.FromException<RetirementStepStatus>(NoBackend());

    /// <inheritdoc />
    public Task<RetirementStepStatus> DeleteChildDiskAsync(VmChildDisk disk, CancellationToken cancellationToken) => Task.FromException<RetirementStepStatus>(NoBackend());

    /// <inheritdoc />
    public Task<RetirementStepStatus> DeleteParentDiskAsync(VmParentDisk disk, CancellationToken cancellationToken) => Task.FromException<RetirementStepStatus>(NoBackend());
}

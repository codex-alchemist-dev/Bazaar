using Bazaar.Contracts.Soul;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;

namespace Bazaar.Server.Vms.Retirement;

/// <summary>
/// The Vms module's <see cref="IVmDiskRetirer"/> (docs/design/16-agent-vms-and-environments.md, "Retire"). Every step goes through
/// <see cref="VmLifecycleService"/>, so the transition table, the per-VM lock and the recorded state apply. Each step is idempotent:
/// a VM already in the state the step wants, or unknown to the store, returns <see cref="RetirementStepStatus.AlreadyDone"/>. A real
/// refusal or a backend failure throws.
/// </summary>
/// <remarks>
/// Golden image parents: the Vms module has no delete for a parent disk yet (<see cref="IVmBackend"/> has no such operation and the
/// image store only seals and verifies). <see cref="DeleteParentDiskAsync"/> therefore checks the guards and then throws
/// <see cref="NotSupportedException"/> rather than inventing backend code. See docs/design/16, "Golden image and rebase".
/// </remarks>
public sealed class VmDiskRetirer(VmLifecycleService lifecycle) : IVmDiskRetirer
{
    /// <inheritdoc />
    /// <remarks>Uses a forced stop: retirement stops the child at once and does not wait for a guest shutdown.</remarks>
    public async Task<RetirementStepStatus> StopAsync(VmChildDisk disk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disk);

        var result = await lifecycle.StopAsync(disk.VmId, StopMode.Force, cancellationToken).ConfigureAwait(false);
        switch (result)
        {
            case VmOperationResult.Applied:
                return RetirementStepStatus.Done;
            case VmOperationResult.Refused { Refusal.Reason: VmRefusalReason.UnknownVm }:
                return RetirementStepStatus.AlreadyDone;
            case VmOperationResult.Refused { Refusal.Reason: VmRefusalReason.ForbiddenTransition } refused when IsNotRunning(refused.Refusal.CurrentState):
                return RetirementStepStatus.AlreadyDone;
            case VmOperationResult.Refused refused:
                throw Refuse("stop", disk.VmId, refused.Refusal);
            default:
                throw new InvalidOperationException($"Unexpected lifecycle result for VM {disk.VmId}.");
        }
    }

    /// <inheritdoc />
    /// <remarks>Calls <see cref="VmLifecycleService.RetireAsync"/>, which removes the VM and its disk in the backend. The VM must be stopped first.</remarks>
    public async Task<RetirementStepStatus> DeleteChildDiskAsync(VmChildDisk disk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disk);

        var result = await lifecycle.RetireAsync(disk.VmId, cancellationToken).ConfigureAwait(false);
        switch (result)
        {
            case VmOperationResult.Applied:
                return RetirementStepStatus.Done;
            case VmOperationResult.Refused { Refusal.Reason: VmRefusalReason.UnknownVm }:
                return RetirementStepStatus.AlreadyDone;
            case VmOperationResult.Refused { Refusal.Reason: VmRefusalReason.ForbiddenTransition, Refusal.CurrentState: VmState.Retired }:
                return RetirementStepStatus.AlreadyDone;
            case VmOperationResult.Refused refused:
                throw Refuse("delete the child disk", disk.VmId, refused.Refusal);
            default:
                throw new InvalidOperationException($"Unexpected lifecycle result for VM {disk.VmId}.");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Checks the guards (no other live children, image retired) and then throws <see cref="NotSupportedException"/>: there is no
    /// parent-disk delete in the Vms module yet (docs/design/16, "Golden image and rebase").
    /// </remarks>
    public Task<RetirementStepStatus> DeleteParentDiskAsync(VmParentDisk disk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disk);
        cancellationToken.ThrowIfCancellationRequested();

        if (disk.OtherLiveChildren > 0)
            throw new InvalidOperationException($"Golden image {disk.ImageId} still has {disk.OtherLiveChildren} live child disk(s); refusing to delete its parent disk.");
        if (!disk.ImageRetired)
            throw new InvalidOperationException($"Golden image {disk.ImageId} is not retired; refusing to delete its parent disk.");

        throw new NotSupportedException(
            $"Deleting golden image parent disk {disk.ImageId} is not supported yet: the Vms module has no parent-disk delete. See docs/design/16-agent-vms-and-environments.md, \"Golden image and rebase\".");
    }

    private static bool IsNotRunning(VmState? state) =>
        state is VmState.Stopped or VmState.Saved or VmState.Checkpointed or VmState.Retired;

    private static InvalidOperationException Refuse(string step, Guid vmId, VmRefusal refusal) =>
        new($"Cannot {step} for VM {vmId}: {refusal.Reason} (recorded state {refusal.CurrentState}, requested {refusal.RequestedState}).");
}

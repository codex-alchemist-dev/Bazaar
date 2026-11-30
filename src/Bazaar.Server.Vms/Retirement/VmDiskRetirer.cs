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
/// Golden image parents: <see cref="DeleteParentDiskAsync"/> re-checks the caller's facts against the Vms store (the image exists and is
/// Retired, and no VM that is not retired was cut from it), then asks the backend that holds the image to delete the disk
/// (<see cref="IVmBackend.DeleteParentImageAsync"/>). Without a backend or an image store (no VM backend is configured) it refuses with
/// <see cref="NotSupportedException"/>. A parent that is already gone counts as success: the backend treats a missing disk that way.
/// See docs/design/16, "Golden image and rebase".
/// </remarks>
public sealed class VmDiskRetirer(VmLifecycleService lifecycle, IVmBackend? backend = null, IGoldenImageLookup? images = null) : IVmDiskRetirer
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
    /// Checks the caller's guards (no other live children, image retired), then the store's own, and then deletes the parent disk.
    /// </remarks>
    public async Task<RetirementStepStatus> DeleteParentDiskAsync(VmParentDisk disk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(disk);
        cancellationToken.ThrowIfCancellationRequested();

        if (disk.OtherLiveChildren > 0)
            throw new InvalidOperationException($"Golden image {disk.ImageId} still has {disk.OtherLiveChildren} live child disk(s); refusing to delete its parent disk.");
        if (!disk.ImageRetired)
            throw new InvalidOperationException($"Golden image {disk.ImageId} is not retired; refusing to delete its parent disk.");
        if (backend is null || images is null)
            throw new NotSupportedException($"Deleting golden image parent disk {disk.ImageId} needs a configured VM backend, and none is.");
        if (!Guid.TryParse(disk.ImageId, out var imageId))
            throw new InvalidOperationException($"Golden image id '{disk.ImageId}' is not a GUID.");

        // The store is the authority, not the caller: a stale or wrong claim never deletes a disk a live VM stands on.
        var image = await images.GetGoldenImageAsync(imageId, cancellationToken).ConfigureAwait(false);
        if (image is null)
            return RetirementStepStatus.AlreadyDone;
        if (image.State != GoldenImageState.Retired)
            throw new InvalidOperationException($"Golden image {imageId} is {image.State}, not Retired; refusing to delete its parent disk.");
        var live = await images.CountLiveChildrenAsync(imageId, cancellationToken).ConfigureAwait(false);
        if (live > 0)
            throw new InvalidOperationException($"Golden image {imageId} still has {live} VM(s) that are not retired; refusing to delete its parent disk.");

        await backend.DeleteParentImageAsync(new ImageVersionId(imageId), image.Backend, cancellationToken).ConfigureAwait(false);
        return RetirementStepStatus.Done;
    }

    private static bool IsNotRunning(VmState? state) =>
        state is VmState.Stopped or VmState.Saved or VmState.Checkpointed or VmState.Retired;

    private static InvalidOperationException Refuse(string step, Guid vmId, VmRefusal refusal) =>
        new($"Cannot {step} for VM {vmId}: {refusal.Reason} (recorded state {refusal.CurrentState}, requested {refusal.RequestedState}).");
}

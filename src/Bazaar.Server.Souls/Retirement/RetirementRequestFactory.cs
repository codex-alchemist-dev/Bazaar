using Bazaar.Contracts.Soul;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>
/// Builds the retirement request for an agent from its live VMs (doc 07 "Retirement"; doc 16 "Retire"): one child disk per VM, so
/// both the Windows and the Linux VM are covered, each held until the retention setting allows deletion, plus the golden image
/// parents of those disks. With no <see cref="IRetirementVmSource"/> (the Vms module is not loaded) the request has no VM steps.
/// </summary>
public sealed class RetirementRequestFactory(IRetirementVmSource? vms, IVmRetentionPolicy retention, TimeProvider clock)
{
    /// <summary>
    /// Builds the request. <paramref name="ownerConfirmed"/> lifts the retention hold on the child disks. <paramref name="retiredAt"/>
    /// anchors a day window to the moment of retirement, so a later run does not slide it forward; it defaults to now.
    /// </summary>
    public async Task<RetirementRequest> BuildAsync(
        SoulRetirementSubject subject,
        bool ownerConfirmed,
        CancellationToken cancellationToken,
        DateTimeOffset? retiredAt = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (vms is null)
            return new RetirementRequest(subject, OwnerConfirmedVmDeletion: ownerConfirmed);

        var list = await vms.ListAsync(subject.AgentId, cancellationToken).ConfigureAwait(false);
        if (list.Count == 0)
            return new RetirementRequest(subject, OwnerConfirmedVmDeletion: ownerConfirmed);

        var retainUntil = (await retention.GetAsync(cancellationToken).ConfigureAwait(false)).RetainUntil(retiredAt ?? clock.GetUtcNow());
        var children = list.Select(vm => new VmChildDisk(vm.VmId, vm.BackendRef, vm.ParentImageId, retainUntil)).ToList();
        var parents = list
            .GroupBy(vm => vm.ParentImageId, StringComparer.Ordinal)
            .Select(group => new VmParentDisk(group.Key, group.Key, group.Max(vm => vm.OtherLiveChildren), group.All(vm => vm.ImageRetired)))
            .ToList();
        return new RetirementRequest(subject, children, parents, ownerConfirmed);
    }
}

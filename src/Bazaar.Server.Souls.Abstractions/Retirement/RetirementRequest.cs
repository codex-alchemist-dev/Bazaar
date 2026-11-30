using Bazaar.Contracts.Soul;

namespace Bazaar.Server.Souls.Retirement;

/// <summary>The Soul and agent being retired. Passport and token revocation are keyed by this pair.</summary>
/// <param name="SoulId">The Soul whose Passport entries are revoked. Its version chain is never touched.</param>
/// <param name="AgentId">The agent whose tokens and VM disks are retired.</param>
public sealed record SoulRetirementSubject(Guid SoulId, Guid AgentId);

/// <summary>
/// The agent's VM child disk (docs/design/16-agent-vms-and-environments.md). The child is stopped at once and deleted
/// after <see cref="RetainUntil"/>.
/// </summary>
/// <param name="VmId">The environment VM row (<c>environment_vm.id</c>).</param>
/// <param name="BackendRef">The hypervisor's identifier for the child disk.</param>
/// <param name="ParentImageId">The golden image the child was cut from. Never deleted by this run.</param>
/// <param name="RetainUntil">The earliest time the child disk may be deleted. Supplied by the caller from the retention setting.</param>
public sealed record VmChildDisk(Guid VmId, string BackendRef, string ParentImageId, DateTimeOffset RetainUntil);

/// <summary>
/// A golden-image parent disk that a retirement may consider deleting (docs/design/16, "Golden image and rebase":
/// the parent is kept until its last child retires).
/// </summary>
/// <param name="ImageId">The golden image row (<c>golden_image.id</c>).</param>
/// <param name="BackendRef">The hypervisor's identifier for the parent disk.</param>
/// <param name="OtherLiveChildren">Live child disks of this parent other than the child being retired in this run.</param>
/// <param name="ImageRetired">True only when the golden image is in the Retired state. A Ready image is never deleted.</param>
public sealed record VmParentDisk(string ImageId, string BackendRef, int OtherLiveChildren, bool ImageRetired);

/// <summary>
/// What one retirement run acts on. An agent has two VMs (Windows and Linux, doc 16), so the VM steps take every disk: each step
/// runs over the whole list, and a disk that is already done is skipped by its port. An empty list means the agent had no VMs, so
/// no VM steps run.
/// </summary>
/// <param name="Subject">The Soul and agent.</param>
/// <param name="ChildDisks">The agent's VM child disks, one per VM. Null or empty for none.</param>
/// <param name="ParentDisks">The golden image parents of those disks, one per image, to consider deleting once their children are gone. Null or empty for none.</param>
/// <param name="OwnerConfirmedVmDeletion">
/// True when the owner has confirmed that the child disks may be deleted. It lifts the retention hold, including the default hold
/// "until the owner confirms" (doc 07, <c>soul.retirement.vm_retention</c>).
/// </param>
public sealed record RetirementRequest(
    SoulRetirementSubject Subject,
    IReadOnlyList<VmChildDisk>? ChildDisks = null,
    IReadOnlyList<VmParentDisk>? ParentDisks = null,
    bool OwnerConfirmedVmDeletion = false);

/// <summary>One VM of the retiring agent, with the facts about its golden image parent that the parent-delete gate needs.</summary>
/// <param name="VmId">The environment VM row.</param>
/// <param name="BackendRef">The hypervisor's identifier for the child disk, or empty when the VM never got one.</param>
/// <param name="ParentImageId">The golden image the child was cut from.</param>
/// <param name="OtherLiveChildren">Live VMs cut from that image that do not belong to this agent.</param>
/// <param name="ImageRetired">True when the golden image is in the Retired state.</param>
public sealed record RetirementVm(Guid VmId, string BackendRef, string ParentImageId, int OtherLiveChildren, bool ImageRetired);

/// <summary>Lists the VMs an agent's retirement acts on. Implemented by the Vms module (doc 16).</summary>
public interface IRetirementVmSource
{
    /// <summary>The agent's VMs that are not yet retired. Empty when it has none.</summary>
    Task<IReadOnlyList<RetirementVm>> ListAsync(Guid agentId, CancellationToken cancellationToken);
}

/// <summary>
/// How long a retired agent's VM child disks are kept (doc 07, <c>soul.retirement.vm_retention</c>). The default is the most
/// protective: kept until the owner confirms.
/// </summary>
/// <param name="UntilOwnerConfirms">True to keep the disks until <see cref="RetirementRequest.OwnerConfirmedVmDeletion"/> is set.</param>
/// <param name="Window">The hold after retirement when <paramref name="UntilOwnerConfirms"/> is false.</param>
public sealed record VmRetention(bool UntilOwnerConfirms, TimeSpan Window)
{
    /// <summary>The most protective retention: kept until the owner confirms.</summary>
    public static VmRetention Default { get; } = new(true, TimeSpan.Zero);

    /// <summary>The earliest time a child disk may be deleted for a retirement at <paramref name="now"/>.</summary>
    public DateTimeOffset RetainUntil(DateTimeOffset now) => UntilOwnerConfirms ? DateTimeOffset.MaxValue : now + Window;
}

/// <summary>Reads the current VM retention setting.</summary>
public interface IVmRetentionPolicy
{
    /// <summary>The retention in force now.</summary>
    Task<VmRetention> GetAsync(CancellationToken cancellationToken);
}

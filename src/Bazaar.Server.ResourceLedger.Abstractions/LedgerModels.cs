using Cdax.Core;

namespace Bazaar.Server.ResourceLedger;

/// <summary>
/// The scarce things a lease can claim (doc 74 section 6.1). The list is closed in v1: a kind carries semantics, so a new kind is a code
/// change plus a migration of the check constraint. Pools are open (any device).
/// </summary>
public enum ResourceKind
{
    /// <summary>GPU memory in MB.</summary>
    VramMb,

    /// <summary>Host RAM committed to VMs and managed Postgres, in MB.</summary>
    RamMb,

    /// <summary>VM processors.</summary>
    VCpu,

    /// <summary>A counted number of concurrently running VM pairs.</summary>
    VmSlot,

    /// <summary>NPU sessions (one per model per device, doc 31).</summary>
    NpuSession,

    /// <summary>Child-disk growth reserved against a volume, in MB.</summary>
    DiskMb,
}

/// <summary>A named capacity on a device: <c>vram_mb</c> on <c>gpu:pci:8086:e20b</c>.</summary>
public sealed record PoolId(ResourceKind Kind, string DeviceKey)
{
    /// <summary>The wire and SQL name of a kind (<c>vram_mb</c>, <c>ram_mb</c>, <c>vcpu</c>, <c>vm_slot</c>, <c>npu_session</c>, <c>disk_mb</c>).</summary>
    public static string KindName(ResourceKind kind) => kind switch
    {
        ResourceKind.VramMb => "vram_mb",
        ResourceKind.RamMb => "ram_mb",
        ResourceKind.VCpu => "vcpu",
        ResourceKind.VmSlot => "vm_slot",
        ResourceKind.NpuSession => "npu_session",
        ResourceKind.DiskMb => "disk_mb",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Parses a kind name. Null when unknown.</summary>
    public static ResourceKind? ParseKind(string name) => name switch
    {
        "vram_mb" => ResourceKind.VramMb,
        "ram_mb" => ResourceKind.RamMb,
        "vcpu" => ResourceKind.VCpu,
        "vm_slot" => ResourceKind.VmSlot,
        "npu_session" => ResourceKind.NpuSession,
        "disk_mb" => ResourceKind.DiskMb,
        _ => null,
    };

    /// <inheritdoc />
    public override string ToString() => $"{KindName(Kind)}@{DeviceKey}";
}

/// <summary>What a pool looks like right now. <see cref="HeldUnits"/> counts active and unconfirmed leases.</summary>
public sealed record PoolState(
    PoolId Id,
    long CapacityUnits,
    long HeldUnits,
    long ReservedHeadroomUnits,
    int ActiveLeases,
    int Waiters,
    string CapacitySource);

/// <summary>Whether a request waits when there is no room (doc 74 section 6.3).</summary>
public enum LeaseMode
{
    /// <summary>Grant now or reject.</summary>
    TryNow,

    /// <summary>Wait in a queue. Off unless <c>ledger.queue_enabled</c> is set.</summary>
    Queue,
}

/// <summary>A claim on a pool (doc 74 section 6.1).</summary>
/// <param name="Holder">Who holds it, in <c>kind:id</c> form, for example <c>agent:charles</c> or <c>service:vm-lifecycle</c>.</param>
/// <param name="Pool">The pool.</param>
/// <param name="Units">How many units, more than zero.</param>
/// <param name="Purpose">A short label such as <c>vm.start</c>. Never content.</param>
/// <param name="IdempotencyKey">A retried reserve with the same key returns the same lease.</param>
/// <param name="Mode">Grant now or queue.</param>
/// <param name="Ttl">How long the lease lives without a refresh; null takes the default.</param>
/// <param name="Priority">Queue order: higher first, then arrival.</param>
public sealed record LeaseRequest(
    Principal Holder,
    PoolId Pool,
    long Units,
    string Purpose,
    string IdempotencyKey,
    LeaseMode Mode = LeaseMode.TryNow,
    TimeSpan? Ttl = null,
    int Priority = 0);

/// <summary>Where a lease is in its life.</summary>
public enum LeaseState
{
    /// <summary>Holding capacity.</summary>
    Active,

    /// <summary>Ended by the holder.</summary>
    Released,

    /// <summary>The TTL lapsed.</summary>
    Expired,

    /// <summary>Ended by an owner-gated force release.</summary>
    ForceReleased,

    /// <summary>Found after a restart and not yet confirmed by its holder. Still holds capacity until the grace period ends.</summary>
    Unconfirmed,
}

/// <summary>A lease. <see cref="Fence"/> is the pool's monotonic counter at the moment of the grant (doc 74 section 6.3).</summary>
public sealed record Lease(
    Guid LeaseId,
    PoolId Pool,
    long Units,
    Principal Holder,
    long Fence,
    DateTimeOffset GrantedAt,
    DateTimeOffset ExpiresAt,
    LeaseState State,
    string? EndReason)
{
    /// <summary>True while the lease holds capacity.</summary>
    public bool HoldsCapacity => State is LeaseState.Active or LeaseState.Unconfirmed;
}

/// <summary>The answer to a reserve. A rejection is a normal answer, not an error (doc 74 section 6.2).</summary>
public abstract record LeaseOutcome;

/// <summary>The lease was granted.</summary>
public sealed record LeaseGranted(Lease Lease, PoolState Pool) : LeaseOutcome;

/// <summary>The request was refused. There is no error code: the caller falls back (CPU, smaller VM, queue).</summary>
public sealed record LeaseRejected(RejectReason Reason, PoolState? Pool) : LeaseOutcome;

/// <summary>The request waits. The lease, once granted, has <see cref="TicketId"/> as its lease id.</summary>
public sealed record LeaseQueued(Guid TicketId, int Position) : LeaseOutcome;

/// <summary>Why a reserve was rejected.</summary>
public enum RejectReason
{
    /// <summary>The pool has no room.</summary>
    InsufficientCapacity,

    /// <summary>No such pool, or no profile to size it from: fail closed.</summary>
    UnknownPool,

    /// <summary>Zero units, an empty key and the like.</summary>
    InvalidRequest,

    /// <summary>A setting forbids it, for example a queue request while queueing is off.</summary>
    PolicyDenied,

    /// <summary>The ledger could not decide, for example the database is down. Callers treat it as a rejection.</summary>
    LedgerUnavailable,
}

/// <summary>A refresh found the lease lapsed, ended, unknown or on another fence. The holder lost the claim: abort or re-reserve. A lapsed lease is never revived.</summary>
public sealed class LeaseLapsedException(Guid leaseId, string reason) : Exception($"Lease {leaseId:D} is lapsed ({reason}).")
{
    /// <summary>The lease.</summary>
    public Guid LeaseId { get; } = leaseId;

    /// <summary>A short code: <c>expired</c>, <c>ended</c>, <c>unknown</c> or <c>fence</c>.</summary>
    public string Reason { get; } = reason;
}

/// <summary>A caller that is not the holder tried to refresh or release a lease.</summary>
public sealed class LeaseHolderMismatchException(Guid leaseId) : Exception($"The caller does not hold lease {leaseId:D}.")
{
    /// <summary>The lease.</summary>
    public Guid LeaseId { get; } = leaseId;
}

/// <summary>A force release was refused by the owner gate.</summary>
public sealed class ForceReleaseDeniedException(Guid leaseId) : Exception($"Force release of lease {leaseId:D} was denied.")
{
    /// <summary>The lease.</summary>
    public Guid LeaseId { get; } = leaseId;
}

/// <summary>
/// The lease ledger (doc 74 section 6). A rejection is a value. An unknown pool is rejected (fail closed). Only a holder can refresh or
/// release its own lease; a different principal needs the owner-gated force release on <see cref="IResourceLedgerAdmin"/>.
/// </summary>
public interface IResourceLedger
{
    /// <summary>Reserves units. Never throws for a capacity or policy outcome: those are <see cref="LeaseRejected"/>.</summary>
    Task<LeaseOutcome> ReserveAsync(LeaseRequest request, CancellationToken ct);

    /// <summary>
    /// Extends a lease by its TTL. The fence is the proof that the caller is the holder it was granted to. Throws
    /// <see cref="LeaseLapsedException"/> when the lease lapsed, ended or is unknown, or the fence is not the lease's: a lapsed lease is
    /// never revived.
    /// </summary>
    Task<Lease> RefreshAsync(Guid leaseId, long fence, CancellationToken ct);

    /// <summary>Like <see cref="RefreshAsync(Guid, long, CancellationToken)"/> and also checks that <paramref name="caller"/> is the holder.</summary>
    Task<Lease> RefreshAsync(Principal caller, Guid leaseId, long fence, CancellationToken ct);

    /// <summary>Releases a lease. Idempotent: releasing an ended lease returns the stored record, so a retry cannot fail a cleanup path.</summary>
    Task<Lease> ReleaseAsync(Guid leaseId, string reason, CancellationToken ct);

    /// <summary>Like <see cref="ReleaseAsync(Guid, string, CancellationToken)"/> and also checks that <paramref name="caller"/> is the holder.</summary>
    Task<Lease> ReleaseAsync(Principal caller, Guid leaseId, string reason, CancellationToken ct);

    /// <summary>A lease by id, or null.</summary>
    Task<Lease?> GetAsync(Guid leaseId, CancellationToken ct);

    /// <summary>A pool's state. An unknown pool is a state with zero capacity.</summary>
    Task<PoolState> GetPoolAsync(PoolId pool, CancellationToken ct);

    /// <summary>Leases that hold capacity (active and unconfirmed).</summary>
    Task<IReadOnlyList<Lease>> ListActiveAsync(CancellationToken ct);
}

/// <summary>Whether a holder's lease is still real after a restart (doc 74 section 6.3 item 3).</summary>
public enum ReconcileVerdict
{
    /// <summary>The holder confirms it: back to active with a fresh TTL.</summary>
    Confirmed,

    /// <summary>The holder knows the claim is gone (the VM is stopped): it ends now, no orphan suspicion.</summary>
    Gone,

    /// <summary>The holder cannot tell. The lease stays unconfirmed until the grace period ends.</summary>
    Unknown,
}

/// <summary>
/// A holder module's side of the restart reconcile: the VM lifecycle compares its leases with the actual backend state (doc 16 already
/// requires that). The ledger never kills a holder; it only stops counting a claim that was not confirmed.
/// </summary>
public interface IResourceReconciler
{
    /// <summary>True when this reconciler owns leases of <paramref name="holder"/>.</summary>
    bool IsHolder(Principal holder);

    /// <summary>The verdict for one unconfirmed lease.</summary>
    Task<ReconcileVerdict> ConfirmAsync(Lease lease, CancellationToken ct);
}

/// <summary>A holder that wants to hear that its lease ended without it asking (expired, force-released).</summary>
public interface ILeaseHolder
{
    /// <summary>True when this holder owns leases of <paramref name="holder"/>.</summary>
    bool IsHolder(Principal holder);

    /// <summary>Called after the ledger ended a lease for a reason other than the holder's own release. Must not throw.</summary>
    Task OnLeaseEndedAsync(Lease lease, CancellationToken ct);
}

/// <summary>Decides whether a principal may force-release another holder's lease (<c>ledger.force_release</c>, a high-impact action, doc 74 section 11).</summary>
public interface IForceReleaseGate
{
    /// <summary>True when the actor may force-release the lease. The default gate says no to everyone.</summary>
    Task<bool> AllowAsync(Principal actor, Lease lease, CancellationToken ct);
}

/// <summary>Operator and system actions on the ledger. Every method takes the acting <see cref="Principal"/> and audits it.</summary>
public interface IResourceLedgerAdmin
{
    /// <summary>
    /// Ends another holder's lease. Needs <see cref="IForceReleaseGate"/> to say yes, else throws
    /// <see cref="ForceReleaseDeniedException"/>. Audited as <c>ledger.lease.force_released</c>.
    /// </summary>
    Task<Lease> ForceReleaseAsync(Principal actor, Guid leaseId, string reason, CancellationToken ct);

    /// <summary>Marks every active lease unconfirmed at server start. They keep holding capacity for the grace period.</summary>
    Task BeginRestartReconcileAsync(CancellationToken ct);

    /// <summary>Asks the reconcilers about each unconfirmed lease. Returns how many were confirmed, ended and left unknown.</summary>
    Task<ReconcileSummary> ReconcileAsync(IReadOnlyList<IResourceReconciler> reconcilers, CancellationToken ct);

    /// <summary>Expires lapsed leases. Returns how many it expired; a pass that would expire more than the burst guard allows expires none and says so.</summary>
    Task<SweepResult> SweepAsync(CancellationToken ct);

    /// <summary>Sets or replaces pool capacities from a profile or an operator pin. A shrink never revokes a holder.</summary>
    Task ApplyCapacitiesAsync(Principal actor, IReadOnlyList<PoolCapacity> capacities, CancellationToken ct);
}

/// <summary>A pool's capacity as the profile or an operator sets it.</summary>
/// <param name="Pool">The pool.</param>
/// <param name="CapacityUnits">Units after headroom. Zero or more.</param>
/// <param name="HeadroomUnits">What was held back, for display.</param>
/// <param name="Overcommit">Multiplier on capacity. 1.0 means none.</param>
/// <param name="Source">Where it came from: <c>profile:&lt;version&gt;</c>, <c>static</c> or <c>operator</c>.</param>
public sealed record PoolCapacity(PoolId Pool, long CapacityUnits, long HeadroomUnits, decimal Overcommit, string Source);

/// <summary>The result of a reconcile pass.</summary>
public sealed record ReconcileSummary(int Confirmed, int Ended, int StillUnknown);

/// <summary>The result of a sweep pass.</summary>
/// <param name="Expired">Leases expired by this pass.</param>
/// <param name="Lapsed">Leases found lapsed.</param>
/// <param name="MassExpiryGuarded">True when more leases lapsed than <c>ledger.max_expire_burst</c> and none were expired: a mass expiry is a clock fault until proven otherwise.</param>
public sealed record SweepResult(int Expired, int Lapsed, bool MassExpiryGuarded);

using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Members;

namespace Bazaar.Server.GcMetadata;

/// <summary>Who is acting on a DM: a principal and its kind. An agent's request or decision is never human consent.</summary>
public readonly record struct DmActor(Guid Id, PrincipalKind Kind);

/// <summary>A DM as the access flow sees it: its id and its active members (not the owner unless the owner is a member).</summary>
public sealed record DmInfo(Guid GcId, IReadOnlyCollection<Guid> ActiveMembers);

/// <summary>Who may decide a request. Mirrors the setting <c>gc.dm_access_approvers</c>; the owner is always an approver.</summary>
public enum DmApprovers
{
    /// <summary>Only the owner.</summary>
    Owner,

    /// <summary>The owner and the other active members of the DM.</summary>
    OwnerOrDmMember,
}

/// <summary>Settings the flow reads.</summary>
/// <param name="Approvers">The value of <c>gc.dm_access_approvers</c>.</param>
/// <param name="ShowOwnerReadMarker">The value of <c>privacy.owner_dm_read_marker</c>; default on.</param>
public sealed record DmAccessOptions(DmApprovers Approvers = DmApprovers.Owner, bool ShowOwnerReadMarker = true);

/// <summary>Supplies the settings the flow reads, fresh on each call so a change of setting applies at once.</summary>
public interface IDmAccessOptionsSource
{
    /// <summary>The current options.</summary>
    ValueTask<DmAccessOptions> GetAsync(CancellationToken ct);
}

/// <summary>An <see cref="IDmAccessOptionsSource"/> that always returns the same options.</summary>
public sealed class StaticDmAccessOptionsSource(DmAccessOptions options) : IDmAccessOptionsSource
{
    /// <inheritdoc />
    public ValueTask<DmAccessOptions> GetAsync(CancellationToken ct) => ValueTask.FromResult(options);
}

/// <summary>Finds a DM. Returns null when the GC does not exist or is not a DM.</summary>
public interface IDmDirectory
{
    /// <summary>The DM with this id, or null.</summary>
    Task<DmInfo?> FindAsync(Guid gcId, CancellationToken ct);
}

/// <summary>Writes the <c>system</c> event in the DM's log for a request or a decision, so both members see it.</summary>
public interface IDmAccessEvents
{
    /// <summary>Appends one system event and returns its seq. <paramref name="kind"/> is <c>access_requested</c>, <c>access_granted</c>, <c>access_denied</c> or <c>access_revoked</c>.</summary>
    Task<long> AppendAsync(Guid gcId, string kind, Guid requestId, Guid requester, Guid actor, CancellationToken ct);
}

/// <summary>What happened to a request or a decision.</summary>
public enum DmAccessOutcome
{
    /// <summary>A new request was recorded.</summary>
    Requested,

    /// <summary>A request was already pending; it is returned unchanged.</summary>
    AlreadyPending,

    /// <summary>The principal already reads this DM (owner, member, or earlier grant).</summary>
    AlreadyAllowed,

    /// <summary>The GC does not exist or is not a DM.</summary>
    NotADm,

    /// <summary>The request was approved.</summary>
    Granted,

    /// <summary>An approved request was revoked, so it grants no read.</summary>
    Revoked,

    /// <summary>The request was denied.</summary>
    Denied,

    /// <summary>The actor may not decide: an agent, a member when only the owner may, or the requester.</summary>
    NotAllowed,

    /// <summary>The request is unknown or was already resolved.</summary>
    NotPending,
}

/// <summary>Result of a request or decision.</summary>
public sealed record DmAccessResult(DmAccessOutcome Outcome, GcAccessRequestRecord? Request);

/// <summary>Result of listing the pending requests for a DM.</summary>
/// <param name="Outcome"><see cref="DmAccessOutcome.Requested"/> carries the list; <see cref="DmAccessOutcome.NotADm"/> or <see cref="DmAccessOutcome.NotAllowed"/> carry none.</param>
/// <param name="Requests">The pending requests, oldest first.</param>
public sealed record DmAccessListResult(DmAccessOutcome Outcome, IReadOnlyList<GcAccessRequestRecord> Requests);

/// <summary>Why a read of a DM was allowed.</summary>
public enum DmReadBasis
{
    /// <summary>Not allowed.</summary>
    None,

    /// <summary>The viewer is an active member.</summary>
    Member,

    /// <summary>The viewer is the owner and not a member.</summary>
    Owner,

    /// <summary>The viewer holds an approved request.</summary>
    Grant,
}

/// <summary>Result of <see cref="IDmReadAuthorizer.AuthorizeReadAsync"/>.</summary>
/// <param name="Allowed">True when the viewer may read.</param>
/// <param name="Basis">Why.</param>
/// <param name="ShowOwnerReadMarker">True when the read is an owner read and the marker setting is on, so clients show that the owner can read this DM.</param>
public sealed record DmReadDecision(bool Allowed, DmReadBasis Basis, bool ShowOwnerReadMarker);

/// <summary>Decides whether a principal may read a DM, and audits owner reads.</summary>
public interface IDmReadAuthorizer
{
    /// <summary>Decides and, for an owner read of a DM the owner is not in, writes the audit entry before returning.</summary>
    Task<DmReadDecision> AuthorizeReadAsync(DmActor viewer, Guid gcId, CancellationToken ct);
}

/// <summary>Files requests and applies decisions for DM access.</summary>
public interface IDmAccessService
{
    /// <summary>A non-member asks to read a DM.</summary>
    Task<DmAccessResult> RequestAsync(DmActor requester, Guid gcId, CancellationToken ct);

    /// <summary>The owner, or an allowed member, grants or denies a pending request.</summary>
    Task<DmAccessResult> DecideAsync(DmActor decider, Guid requestId, bool approve, CancellationToken ct);

    /// <summary>The owner, or an allowed member, revokes an approved request so it no longer grants a read.</summary>
    Task<DmAccessResult> RevokeAsync(DmActor decider, Guid requestId, CancellationToken ct);

    /// <summary>The pending requests for a DM, for whoever may decide them. Anyone else gets <see cref="DmAccessOutcome.NotAllowed"/>.</summary>
    Task<DmAccessListResult> ListPendingAsync(DmActor viewer, Guid gcId, CancellationToken ct);
}

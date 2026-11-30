namespace Bazaar.Server.Gc.Members;

/// <summary>Status values of a <c>gc_access_request</c> row.</summary>
public static class GcAccessStatus
{
    /// <summary>Waiting for a decision.</summary>
    public const string Pending = "pending";

    /// <summary>The requester may read the GC from <see cref="GcAccessRequestRecord.DecidedSeq"/> on.</summary>
    public const string Approved = "approved";

    /// <summary>The request was refused.</summary>
    public const string Denied = "denied";

    /// <summary>An approved request that was later revoked; it grants nothing.</summary>
    public const string Revoked = "revoked";
}

/// <summary>A row of <c>gc_access_request</c>: a non-owner principal's request to read a DM or Thinking GC.</summary>
/// <param name="Id">Request id.</param>
/// <param name="GcId">The GC the request is for.</param>
/// <param name="Requester">The principal asking to read the GC.</param>
/// <param name="Status">One of <see cref="GcAccessStatus"/>.</param>
/// <param name="CreatedAt">When the request was made.</param>
/// <param name="DecidedBy">The principal that approved or denied it, or null while pending.</param>
/// <param name="DecidedSeq">Seq of the grant's <c>system</c> event. An approval without one grants nothing yet.</param>
/// <param name="DecidedAt">When it was decided, or null while pending.</param>
public sealed record GcAccessRequestRecord(
    Guid Id,
    Guid GcId,
    Guid Requester,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? DecidedBy = null,
    long? DecidedSeq = null,
    DateTimeOffset? DecidedAt = null);

/// <summary>The decisions a pending access request can take. Withdrawal is not a decision made here.</summary>
public enum GcAccessDecision
{
    /// <summary>The requester may read the GC (see <c>GcAccessPolicy</c>).</summary>
    Approved,

    /// <summary>The request is refused.</summary>
    Denied,
}

/// <summary>
/// The one store of DM and Thinking GC access requests and their decisions (docs/design/01-gc-data-model.md, Membership and
/// permissions, and the DM owner-read flow). Recording a decision never grants membership: the read rule in <c>GcAccessPolicy</c>
/// reads the approved rows, and membership is a separate write. The DM access flow (<c>IDmAccessService</c>, GC metadata module)
/// is the only writer in a running server.
/// </summary>
public interface IGcAccessRequestStore
{
    /// <summary>Records a pending request by <paramref name="requester"/> to read <paramref name="gcId"/>.</summary>
    /// <exception cref="GcNotFoundException">The GC does not exist.</exception>
    Task<Guid> CreateAsync(Guid gcId, Guid requester, CancellationToken ct);

    /// <summary>The pending requests for one GC, oldest first. Resolved requests are not returned.</summary>
    Task<IReadOnlyList<GcAccessRequestRecord>> ListPendingAsync(Guid gcId, CancellationToken ct);

    /// <summary>Every request for one GC in any state, oldest first.</summary>
    Task<IReadOnlyList<GcAccessRequestRecord>> ListAsync(Guid gcId, CancellationToken ct);

    /// <summary>One request, or null when unknown.</summary>
    Task<GcAccessRequestRecord?> GetAsync(Guid requestId, CancellationToken ct);

    /// <summary>
    /// Records <paramref name="decision"/> on a pending request, with the resolving principal and time.
    /// Returns false when the request is unknown or already resolved; a resolved request is never changed.
    /// </summary>
    Task<bool> ResolveAsync(Guid requestId, GcAccessDecision decision, Guid decidedBy, DateTimeOffset decidedAt, CancellationToken ct);

    /// <summary>
    /// Records the seq of the grant's <c>system</c> event on a resolved request. A grant reads forward from this seq, and an approved
    /// request without one grants nothing, so a read fails closed until this call lands. Set once; a later call changes nothing.
    /// </summary>
    Task SetDecidedSeqAsync(Guid requestId, long seq, CancellationToken ct);

    /// <summary>
    /// Revokes an approved request so it no longer grants a read. Returns false when the request is unknown or not approved.
    /// </summary>
    Task<bool> RevokeAsync(Guid requestId, Guid revokedBy, DateTimeOffset revokedAt, CancellationToken ct);
}

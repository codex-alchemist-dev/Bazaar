using Bazaar.Server.Gc.Model;

namespace Bazaar.Server.Gc.Members;

/// <summary>A row of <c>gc_access_request</c>: a non-owner principal's request to read a DM or Thinking GC.</summary>
/// <param name="Id">Request id.</param>
/// <param name="GcId">The GC the request is for.</param>
/// <param name="Requester">The principal asking to read the GC.</param>
/// <param name="Status">Always <c>pending</c> for rows returned by <see cref="IGcAccessRequestStore.ListPendingAsync"/>.</param>
/// <param name="CreatedAt">When the request was made.</param>
public sealed record GcAccessRequestRecord(Guid Id, Guid GcId, Guid Requester, string Status, DateTimeOffset CreatedAt);

/// <summary>The decisions a pending access request can take. Withdrawal is not a decision made here.</summary>
public enum GcAccessDecision
{
    /// <summary>The requester may read the GC (see <see cref="GcAccessPolicy"/>).</summary>
    Approved,

    /// <summary>The request is refused.</summary>
    Denied,
}

/// <summary>
/// Records DM and Thinking GC access requests and their decisions (docs/design/01-gc-data-model.md, Membership and
/// permissions). Recording a decision never grants membership: the read rule in <see cref="GcAccessPolicy"/> reads
/// the approved rows, and membership is a separate write.
/// </summary>
public interface IGcAccessRequestStore
{
    /// <summary>Records a pending request by <paramref name="requester"/> to read <paramref name="gcId"/>.</summary>
    /// <exception cref="GcNotFoundException">The GC does not exist.</exception>
    Task<Guid> CreateAsync(Guid gcId, Guid requester, CancellationToken ct);

    /// <summary>The pending requests for one GC, oldest first. Resolved requests are not returned.</summary>
    Task<IReadOnlyList<GcAccessRequestRecord>> ListPendingAsync(Guid gcId, CancellationToken ct);

    /// <summary>
    /// Records <paramref name="decision"/> on a pending request, with the resolving principal and time.
    /// Returns false when the request is unknown or already resolved; a resolved request is never changed.
    /// </summary>
    Task<bool> ResolveAsync(Guid requestId, GcAccessDecision decision, Guid decidedBy, DateTimeOffset decidedAt, CancellationToken ct);
}

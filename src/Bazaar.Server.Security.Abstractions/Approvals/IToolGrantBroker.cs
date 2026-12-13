using Bazaar.Server.Security.Policy;

namespace Bazaar.Server.Security.Approvals;

/// <summary>
/// Finds the stored approval rows that match one call by agent, tool and dispatch hash (doc 15, "Approval flow"). Kept apart from
/// <see cref="IApprovalStore"/> so a store that cannot search by hash does not have to.
/// </summary>
public interface IApprovalGrantLookup
{
    /// <summary>
    /// The newest row of the agent for the tool with exactly this dispatch hash, in <paramref name="status"/>, whose expiry is after
    /// <paramref name="now"/>. Null when there is none.
    /// </summary>
    /// <param name="agentId">The agent, as the approval rows identify it.</param>
    /// <param name="tool">Tool name.</param>
    /// <param name="argsHash">The dispatch hash (<see cref="DispatchHash"/>).</param>
    /// <param name="status">The status to match, normally <see cref="ApprovalStatus.Approved"/> or <see cref="ApprovalStatus.Pending"/>.</param>
    /// <param name="now">The reference time for expiry.</param>
    /// <param name="ct">Cancels the read.</param>
    ValueTask<ApprovalRequest?> FindAsync(string agentId, string tool, byte[] argsHash, ApprovalStatus status, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>Where and why a request was filed, for the chat line and the card (doc 15, "Chat lines, note and revoke").</summary>
/// <param name="GcId">The GC the asking turn ran in. Null when the turn has no chat; then no line is posted.</param>
/// <param name="TurnId">The asking turn, used as the agent's post origin for the "approval needed" line.</param>
/// <param name="Note">A short system-written reason (at most 300 characters). Never model text.</param>
public sealed record ApprovalFiling(Guid? GcId, Guid? TurnId, string? Note);

/// <summary>How the owner's signed decision ended a request, for the outcome line.</summary>
public enum ApprovalOutcomeKind
{
    /// <summary>The owner approved the call.</summary>
    Approved,

    /// <summary>The owner refused the call.</summary>
    Denied,

    /// <summary>The owner withdrew an approved, unused grant.</summary>
    Revoked,
}

/// <summary>
/// Says in the request's GC what happened to an approval (doc 15 "Chat lines, note and revoke", PROPOSED; owner rule: GCs are visual). Optional:
/// without one nothing is posted. An implementation never throws into the approval flow, and a posting failure never changes an approval.
/// </summary>
public interface IApprovalNotifier
{
    /// <summary>A new request was filed: the agent asks the owner, in its GC, with the approval attached. A request with no GC posts nothing.</summary>
    ValueTask FiledAsync(ApprovalRequest request, Guid? turnId, CancellationToken ct = default);

    /// <summary>The owner's signed decision (or revoke) was recorded: the outcome is said in the request's GC.</summary>
    ValueTask DecidedAsync(ApprovalRequest request, ApprovalOutcomeKind outcome, CancellationToken ct = default);
}

/// <summary>
/// What the general tool dispatcher needs from the approval flow (doc 15): the verified grant for a call, the owner request for a call
/// that has none, and the single-use consume once the call ran. The model never supplies a grant; the dispatcher looks it up by the
/// call's own dispatch hash.
/// </summary>
public interface IToolGrantBroker
{
    /// <summary>
    /// A grant that covers exactly this call: approved by the owner's signed decision, not expired, not consumed, same agent, tool and
    /// hash. Null in every other case, with no detail.
    /// </summary>
    ValueTask<VerifiedApproval?> FindGrantAsync(DispatchContext context, CancellationToken ct = default);

    /// <summary>
    /// Makes sure an owner request for this call exists and returns its id. A live pending request for the same hash is returned, not
    /// duplicated. Null when none was filed (request cap, malformed arguments).
    /// </summary>
    ValueTask<Guid?> FileAsync(DispatchContext context, ApprovalFiling? filing = null, CancellationToken ct = default);

    /// <summary>Marks the grant used after its call ran. Single-use: a second consume returns false.</summary>
    ValueTask<bool> ConsumeAsync(Guid approvalId, DateTimeOffset now, CancellationToken ct = default);
}

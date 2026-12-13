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
    ValueTask<Guid?> FileAsync(DispatchContext context, CancellationToken ct = default);

    /// <summary>Marks the grant used after its call ran. Single-use: a second consume returns false.</summary>
    ValueTask<bool> ConsumeAsync(Guid approvalId, DateTimeOffset now, CancellationToken ct = default);
}

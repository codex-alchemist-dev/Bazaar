namespace Bazaar.Server.Security.Approvals;

/// <summary>
/// One owner approval that covers a call the agent has not made yet: approved, not expired and not consumed (doc 15).
/// It names the tool and the expiry only. The arguments hash, payload and signature stay with the approval row.
/// </summary>
/// <param name="Tool">Tool the approval covers.</param>
/// <param name="ExpiresAt">The approval is void at or after this time.</param>
public sealed record GrantedApproval(string Tool, DateTimeOffset ExpiresAt);

/// <summary>
/// Read-only view of an agent's live approvals for the permission snapshot (doc 17). It never grants or consumes anything.
/// Each read fails closed: an implementation that cannot answer throws, and the caller refuses to show a snapshot.
/// </summary>
public interface IGrantedApprovalReader
{
    /// <summary>The agent's approved, unexpired, unconsumed approvals at <paramref name="now"/>, soonest expiry first.</summary>
    /// <param name="agentId">The agent, as the approval rows identify it. Must not be blank.</param>
    /// <param name="now">The reference time for expiry.</param>
    /// <param name="ct">Cancels the read.</param>
    ValueTask<IReadOnlyList<GrantedApproval>> ListGrantedAsync(string agentId, DateTimeOffset now, CancellationToken ct = default);
}

namespace Bazaar.Server.CodingPermissions;

/// <summary>Lists the ids of approved, unexpired approval rows for one agent, session, tool and dispatch hash. Candidates only; the caller re-checks each row.</summary>
public interface IApprovedPushApprovalIds
{
    /// <summary>The candidate ids, earliest expiry first. May throw on a store failure.</summary>
    ValueTask<IReadOnlyList<Guid>> FindIdsAsync(string agentId, Guid sessionId, string tool, byte[] argsHash, DateTimeOffset now, CancellationToken cancellationToken);
}

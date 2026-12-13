namespace Bazaar.Server.Agents.Scheduling;

/// <summary>
/// Names the GC an agent was last woken in (PROPOSED, doc 06 "Loop guards"), so a wake trip, which has no GC of its own, can post its notice
/// there. Null when the agent has never been woken by a GC line.
/// </summary>
public interface IAgentLastGcSource
{
    /// <summary>The GC of the agent's most recent inbox item that came from a GC line, or null.</summary>
    Task<Guid?> LastGcAsync(Guid agentId, CancellationToken cancellationToken);
}

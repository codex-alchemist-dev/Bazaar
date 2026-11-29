namespace Bazaar.Server.Agents.Data;

/// <summary>Durable access to the <c>agent</c> table (doc 06, "Lifecycle"): create, look up, list and move agents through their lifecycle.</summary>
public interface IAgentStore : IAgentDirectoryReader
{
    /// <summary>
    /// Creates an agent in <see cref="AgentState.Created"/>. Returns its id. With an <see cref="IAgentHandleAssigner"/>, the new
    /// agent also gets its default mention handle (a slug of <paramref name="name"/>); a name with no usable slug leaves it
    /// without one.
    /// </summary>
    /// <remarks>
    /// The handle is written after the agent row, not in one transaction. If that write throws, the agent exists without a
    /// handle: do not create it again; call <see cref="IAgentHandleAssigner.EnsureAgentHandleAsync"/> for the same id instead.
    /// </remarks>
    Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default);

    /// <summary>Returns the id of every agent. Used by the default policy grant repair (doc 45, section 1.15).</summary>
    Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default);

    /// <summary>One agent's row, or null when there is no such agent.</summary>
    Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default);

    /// <summary>
    /// Moves the agent from <paramref name="fromState"/> to <paramref name="toState"/> only if it is still in <paramref name="fromState"/>.
    /// Returns false when the state changed underneath the caller. Throws when the move is not in the lifecycle.
    /// </summary>
    Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default);

    /// <summary>One agent's id, name, free-text role and model label (each null when unset), or null when there is no such agent. Retired agents are included.</summary>
    Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default);
}

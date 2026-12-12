namespace Bazaar.Server.Agents.Data;

/// <summary>
/// Sets an agent's free-text role (doc 24, Org directory fields) when it has none. A separate port, so <see cref="IAgentStore"/> keeps its
/// members; the production implementation is <c>AgentRepository</c>. The team setup step uses it to give a hired roster agent its role name.
/// </summary>
public interface IAgentRoleWriter
{
    /// <summary>
    /// Sets the role only while it is null, so a role the owner or the agent set is never overwritten. Returns true when this call set it,
    /// false when the agent is unknown or already has a role.
    /// </summary>
    Task<bool> SetRoleIfUnsetAsync(Guid agentId, string role, CancellationToken ct = default);
}

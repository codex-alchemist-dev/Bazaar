namespace Bazaar.Server.Agents.Scheduling;

/// <summary>
/// The tools one agent is granted (doc 06, "Created"; doc 15 capability classes). A woken turn is offered only the catalogue
/// entries its agent's grants name, so the grant is the agent's, never the operator's. An agent with no grants gets no tools.
/// </summary>
public interface IAgentToolGrants
{
    /// <summary>The names of the tools the agent is granted now, ordered by name. Revoked grants are not returned.</summary>
    Task<IReadOnlyList<string>> GrantedToolsAsync(Guid agentId, CancellationToken cancellationToken);
}

/// <summary>
/// Writes <c>agent_tool_grant</c> rows. Only the paths a Tier 2 approval drives call it (doc 07, "Promotion"; doc 15): the Talent Pool
/// hire after it has checked the owner's approval of the template's tool list. It does not decide whether a grant is approved.
/// </summary>
public interface IAgentToolGrantWriter
{
    /// <summary>Grants a tool to an agent, or reactivates a revoked grant.</summary>
    Task GrantAsync(Guid agentId, string tool, string grantedBy, CancellationToken cancellationToken);
}

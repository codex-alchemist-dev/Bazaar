namespace Bazaar.Server.Gateway.Policy;

/// <summary>Reads one agent's policy. Returns null for an agent that has none, which the resolver treats as denied.</summary>
public interface IAgentPolicyStore
{
    ValueTask<AgentModelPolicy?> GetAsync(string agentId, CancellationToken cancellationToken);
}

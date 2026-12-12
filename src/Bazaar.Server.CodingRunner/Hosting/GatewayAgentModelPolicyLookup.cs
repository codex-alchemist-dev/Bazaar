using Bazaar.Server.Gateway.Policy;

namespace Bazaar.Server.CodingRunner;

/// <summary>Reads an agent's model policy from the gateway's policy store for the derived model record (doc 17, "Model record of a hired agent").</summary>
internal sealed class GatewayAgentModelPolicyLookup(IAgentPolicyStore policies) : IAgentModelPolicyLookup
{
    public async Task<AgentModelPolicyFacts?> GetAsync(string agentId, CancellationToken cancellationToken)
    {
        var policy = await policies.GetAsync(agentId, cancellationToken).ConfigureAwait(false);
        return policy is null ? null : new AgentModelPolicyFacts(policy.DefaultRoute, policy.Entries);
    }
}

/// <summary>The lookup when the gateway's policy store is not installed: no agent has a stored policy, so no record is derived.</summary>
internal sealed class NoAgentModelPolicyLookup : IAgentModelPolicyLookup
{
    public Task<AgentModelPolicyFacts?> GetAsync(string agentId, CancellationToken cancellationToken) => Task.FromResult<AgentModelPolicyFacts?>(null);
}

using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingPermissions.Git;
using Bazaar.Server.CodingRunner;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

/// <summary>Composes the agent-facing coding ports: the git identity, the push sessions and the tool host context.</summary>
public static class CodingHarnessAgentPorts
{
    /// <summary>
    /// Registers the agent sources when <c>Coding:Harness:Enabled</c> is true; registers nothing otherwise. Throws at registration,
    /// naming the key, when <c>Coding:Harness:Git:AppNoreplyEmail</c>, the timeout or a model entry is bad. A registration the host made
    /// first wins (TryAdd). Call it with the same configuration as <c>AddBazaarCodingHarness</c>.
    /// </summary>
    public static IServiceCollection AddBazaarCodingHarnessAgentPorts(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!(bool.TryParse(configuration["Coding:Harness:Enabled"], out var enabled) && enabled))
        {
            return services;
        }

        services.AddBazaarCodingGitIdentity(configuration);
        services.AddBazaarCodingPushSessions(configuration);
        services.TryAddSingleton<IAgentModelPolicyLookup>(sp => sp.GetService<Bazaar.Server.Gateway.Policy.IAgentPolicyStore>() is { } store
            ? new GatewayAgentModelPolicyLookup(store)
            : new NoAgentModelPolicyLookup());
        services.AddBazaarCodingToolHostContext(configuration);
        return services;
    }
}

/// <summary>Reads an agent's model policy for the coding harness's derived model record (doc 17, "Model record of a hired agent").</summary>
internal sealed class GatewayAgentModelPolicyLookup(Bazaar.Server.Gateway.Policy.IAgentPolicyStore policies) : IAgentModelPolicyLookup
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

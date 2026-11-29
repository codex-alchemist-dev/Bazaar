using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Security.Policy;

/// <summary>
/// The Security implementation of the agent tool policy and session taint (doc 15). The Agents module depends only on the
/// abstractions, so the host composes these with the Agents component.
/// </summary>
public static class AgentToolPolicyServiceCollectionExtensions
{
    /// <summary>Registers the policy engine every tool call goes through, and the session taint directory modules read.</summary>
    public static IServiceCollection AddAgentToolPolicyAndTaint(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IToolPolicyEngine>(sp => new ToolPolicyEngine(
            sp.GetRequiredService<CapabilityRegistry>(),
            sp.GetRequiredService<IRateBucketStore>(),
            sp.GetRequiredService<PolicyOptions>()));
        services.AddAgentSessionTaint();
        return services;
    }
}

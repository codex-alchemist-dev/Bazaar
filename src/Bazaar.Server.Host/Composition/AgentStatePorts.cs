using Bazaar.Server.Agents.Turns;
using Bazaar.Server.CodingPermissions.Git;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

/// <summary>Binds the agent-state ports the identity leases need, whether or not the coding harness is on.</summary>
public static class AgentStatePorts
{
    /// <summary>
    /// Identity leases need the agent-state reader, so the state ports are bound for every host, not behind <c>Coding:Harness:Enabled</c>.
    /// A quarantine store another module bound wins; with none, every agent reads as quarantined (fail closed). TryAdd throughout.
    /// </summary>
    public static IServiceCollection AddBazaarAgentStatePorts(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddRunningTurnRegistry();
        services.TryAddSingleton<Bazaar.Server.Security.Quarantine.IQuarantineStore, UnconfiguredQuarantineStore>();
        services.AddBazaarCodingPushSessions(configuration);
        return services;
    }
}

using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingPermissions.Git;
using Bazaar.Server.CodingRunner;
using Microsoft.Extensions.Configuration;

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
        services.AddBazaarCodingToolHostContext(configuration);
        return services;
    }
}

using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Setup.FirstRun.Gateway;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.Seeding;

/// <summary>
/// Gateway seeding (docs/design/BAZAAR-COMPONENTS.md section 6 rule 9): the provider-aware writes that need the gateway tables
/// and the provider options together, so no neutral gateway project may hold them. It writes the config-defined provider rows,
/// seeds the dev agents' policy, and backs the first-run gateway ports with the gateway tables.
/// </summary>
public sealed class GatewaySeedingComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-seeding",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        Provides: ["gateway:seeding"],
        Description: "Writes the config-defined gateway provider rows, seeds the dev agents' model policy and backs the first-run gateway ports with the gateway tables.",
        Tags: ["ai-gateway", "adapter", "setup"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        // The gateway tables and directory come from the gateway and its Postgres provider, which are soft dependencies: a seeding part
        // whose store is not composed idles instead of failing the host (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        services.AddHostedServiceOrIdle(
            Manifest.Id,
            "provider-rows",
            [typeof(IGatewayDirectory), typeof(GatewayDirectoryRepository)],
            sp => ActivatorUtilities.CreateInstance<GatewayProviderRowSync>(sp));
        services.AddHostedServiceOrIdle(
            Manifest.Id,
            "dev-agent-policy",
            [typeof(AgentModelPolicyRepository)],
            sp => ActivatorUtilities.CreateInstance<DevAgentPolicySeed>(sp));
        services.TryAddSingleton<IClaudeSourceDirectory, GatewayClaudeSourceDirectory>();
        services.TryAddSingleton<IDefaultAgentPolicyStore, GatewayDefaultAgentPolicyStore>();
        services.AddSingleton<IAgentDefaultPolicyGrant, AgentDefaultPolicyGrantAdapter>();
        services.AddSingleton<IAgentPolicyPresence, AgentPolicyPresenceAdapter>();
    }
}

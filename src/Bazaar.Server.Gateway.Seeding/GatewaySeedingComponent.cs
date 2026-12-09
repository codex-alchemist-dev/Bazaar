using Bazaar.Server.Agents.Data;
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
        services.AddHostedService<GatewayProviderRowSync>();
        services.AddHostedService<DevAgentPolicySeed>();
        services.TryAddSingleton<IClaudeSourceDirectory, GatewayClaudeSourceDirectory>();
        services.TryAddSingleton<IDefaultAgentPolicyStore, GatewayDefaultAgentPolicyStore>();
        services.AddSingleton<IAgentDefaultPolicyGrant, AgentDefaultPolicyGrantAdapter>();
        services.AddSingleton<IAgentPolicyPresence, AgentPolicyPresenceAdapter>();
    }
}

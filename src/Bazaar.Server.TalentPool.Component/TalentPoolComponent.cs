using Bazaar.Server.Agents.Data;
using Bazaar.Server.Council.Hiring;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Souls;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.TalentPool.Component;

/// <summary>
/// The Talent Pool as a Bazaar Component (docs/design/25 WP8). The <c>talent_pool</c> migration namespace and the Postgres stores live in
/// <c>Bazaar.Server.TalentPool.Postgres</c>, which the host composes with <c>AddBazaarTalentPoolPostgres</c>. The Council service, the
/// gateway directory, the agent repository and the Soul services come from their own components; resolving <see cref="ITalentPool"/>
/// fails with the missing service's name when one is absent.
/// </summary>
public sealed class TalentPoolComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key.</summary>
    public const string MigrationProvider = "talent_pool";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "talent-pool",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:talent-pool"],
        SoftDependsOn: ["agent-turns", "souls"],
        Description: "Talent Pool feature that stores agent templates for hiring, with hire and retirement run as Council motions.",
        Tags: ["agents", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<ITalentModelWhitelist, GatewayTalentModelWhitelist>();
        services.TryAddSingleton<IAgentCreator>(sp => new AgentRepositoryCreator(sp.GetRequiredService<IAgentStore>()));
        services.TryAddSingleton<ISoulVersionAppender>(sp => new SoulVersionAppender(sp.GetRequiredService<ISoulVersioning>()));
        services.TryAddSingleton<IAgentModelPolicyWriter>(sp => new GatewayModelPolicyWriter(sp.GetRequiredService<AgentModelPolicyRepository>()));
        services.TryAddSingleton<ITalentInstantiator, SoulTalentInstantiator>();
        services.TryAddSingleton<TalentToolGrantApprover>();
        services.AddBazaarCouncilHiring();
        services.AddBazaarTalentPool();
    }
}

using Bazaar.Contracts.Soul;
using Bazaar.Degradation;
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
        // Soft: the Soul and gateway services only matter when a talent is instantiated. Without them the library and grants still work,
        // and instantiating a talent answers "unavailable" (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        SoftDependsOn: ["souls", "gateway", "agent-turns", "degradation"],
        Description: "Talent Pool feature that stores agent templates for hiring, with hire and retirement run as Council motions.",
        Tags: ["agents", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton<ITalentModelWhitelist, GatewayTalentModelWhitelist>();
        services.TryAddSingletonOrUnavailable<IAgentCreator>(
            ManifestDefinition.Id,
            "instantiate",
            [typeof(IAgentStore)],
            sp => new AgentRepositoryCreator(sp.GetRequiredService<IAgentStore>()),
            part => new UnavailableTalentPorts(part));
        services.TryAddSingletonOrUnavailable<ISoulVersionAppender>(
            ManifestDefinition.Id,
            "instantiate",
            [typeof(ISoulVersioning)],
            sp => new SoulVersionAppender(sp.GetRequiredService<ISoulVersioning>()),
            part => new UnavailableTalentPorts(part));
        services.TryAddSingletonOrUnavailable<IAgentModelPolicyWriter>(
            ManifestDefinition.Id,
            "instantiate",
            [typeof(AgentModelPolicyRepository)],
            sp => new GatewayModelPolicyWriter(sp.GetRequiredService<AgentModelPolicyRepository>()),
            part => new UnavailableTalentPorts(part));
        services.TryAddSingleton<ITalentInstantiator, SoulTalentInstantiator>();
        services.TryAddSingleton<TalentToolGrantApprover>();
        services.AddBazaarCouncilHiring();
        services.AddBazaarTalentPool();
    }
}

/// <summary>
/// The stand-in for the instantiation ports when the Soul or agent-store services are missing. Each call fails with
/// <see cref="PartUnavailableException"/>, so a talent cannot be instantiated and nothing else is affected.
/// </summary>
internal sealed class UnavailableTalentPorts(DegradedPart part) : IAgentCreator, ISoulVersionAppender, IAgentModelPolicyWriter
{
    /// <inheritdoc />
    public Task<Guid> CreateAsync(string name, CancellationToken ct) => Task.FromException<Guid>(new PartUnavailableException(part));

    /// <inheritdoc />
    public Task AppendAsync(SoulVersionAppend append, CancellationToken ct) => Task.FromException(new PartUnavailableException(part));

    /// <inheritdoc />
    public Task SaveAsync(Guid agentId, IReadOnlyList<string> models, string changedBy, CancellationToken ct) =>
        Task.FromException(new PartUnavailableException(part));
}

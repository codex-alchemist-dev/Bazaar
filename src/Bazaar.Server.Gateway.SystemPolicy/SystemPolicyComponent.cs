using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.SystemPolicy;

/// <summary>
/// Gateway system-agent policy seeding as a Bazaar Component (docs/design/05-model-gateway.md, "System-agent policy seeding").
/// Needs the gateway's repositories (<c>AddBazaarGateway</c>) and the settings store.
/// </summary>
public sealed class SystemPolicyComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-system-policy",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["settings"],
        SoftDependsOn: ["gateway"],
        Provides: ["gateway:system-policy"],
        Description: "Seeds the system-agent model policy into the gateway, and lets other modules add their own policy sources.",
        Tags: ["ai-gateway", "settings"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarSystemPolicy();
    }
}

/// <summary>DI registration for the seeder. Other modules add their own <see cref="ISystemAgentPolicySource"/>.</summary>
public static class SystemPolicyServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarSystemPolicy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISystemPolicyStore, RepositorySystemPolicyStore>();
        services.AddDegradationNeed("gateway-system-policy", "embeddings-policy", typeof(IEmbeddingRouteSource), typeof(IGatewayDirectory));
        services.AddSingleton<ISystemAgentPolicySource>(sp =>
            sp.Missing("gateway-system-policy", "embeddings-policy", [typeof(IEmbeddingRouteSource), typeof(IGatewayDirectory)]) is null
                ? new EmbeddingsPolicySource(
                    sp.GetRequiredService<IEmbeddingRouteSource>(),
                    sp.GetRequiredService<IGatewayDirectory>(),
                    sp.GetRequiredService<ILogger<EmbeddingsPolicySource>>())
                : new UnavailableEmbeddingsPolicySource());
        services.TryAddSingleton<SystemAgentPolicySeeder>();
        services.AddHostedServiceOrIdle(
            "gateway-system-policy",
            "seeding",
            [typeof(AgentModelPolicyRepository)],
            sp => sp.GetRequiredService<SystemAgentPolicySeeder>());
        return services;
    }
}

/// <summary>Declares nothing while the gateway's embedding route source is missing, so no policy row is written.</summary>
internal sealed class UnavailableEmbeddingsPolicySource : ISystemAgentPolicySource
{
    public string AgentId => EmbeddingsPolicySource.EmbeddingsAgentId;

    public ValueTask<SystemAgentPolicyDeclaration?> DeclareAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<SystemAgentPolicyDeclaration?>(null);
}

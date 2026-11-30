using Bazaar.Server.Gateway.Postgres;
using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.DefaultRoutes;

/// <summary>
/// Default delegated routes as a Bazaar Component (doc 05, "Delegated routes"): seeds the <c>custom/*</c> route of Charles and the
/// juniors when FreeLLMAPI (an <see cref="IDelegatedRouteProvider"/>) is installed. Needs the gateway's repositories
/// (<c>AddBazaarGateway</c>) and the settings store.
/// </summary>
public sealed class DefaultRoutesComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-default-routes",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["settings"],
        Provides: ["gateway:default-routes"],
        // Soft: the gateway repositories hold the routes. Without them the seeder is idle (health: gateway-default-routes:seeder degraded).
        SoftDependsOn: ["gateway"],
        Description: "Seeds the default custom/* delegated routes when FreeLLMAPI is installed.",
        Tags: ["gateway", "routing"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarDefaultRoutes();
    }
}

/// <summary>DI registration for the default-route seeder.</summary>
public static class DefaultRoutesServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarDefaultRoutes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IDelegatedRoutePresetSource, RosterDelegatedRoutePresetSource>();
        services.TryAddSingleton<IDelegatedWhitelistSource, SettingsDelegatedWhitelistSource>();
        services.TryAddSingleton<IDelegatedRouteStore, RepositoryDelegatedRouteStore>();
        services.TryAddSingleton<DefaultDelegatedRouteSeeder>();
        services.AddHostedServiceOrIdle("gateway-default-routes", "seeder", [typeof(GatewayDirectoryRepository)], sp => sp.GetRequiredService<DefaultDelegatedRouteSeeder>());
        return services;
    }
}

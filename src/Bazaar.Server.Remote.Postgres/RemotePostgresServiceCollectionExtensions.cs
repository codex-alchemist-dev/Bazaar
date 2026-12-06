using Bazaar.Server.Components.Remote;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Remote.Postgres;

/// <summary>Registers the Postgres store and the admin panel's Postgres directories of the remote auth module.</summary>
public static class RemotePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresRefreshCredentialStore"/> as <see cref="IRefreshCredentialStore"/> (TryAdd) and the admin panel's
    /// user and device read ports over <see cref="PostgresAdminDirectory"/> (TryAdd). Needs an <c>NpgsqlDataSource</c> in the container.
    /// Call it before <c>AddBazaarRemoteAdminPorts</c>, so the Postgres directories win over the store-backed fallbacks.
    /// </summary>
    public static IServiceCollection AddBazaarRemotePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRefreshCredentialStore, PostgresRefreshCredentialStore>();
        // Read ports for the admin panel (doc 51 section 5). A missing NpgsqlDataSource fails at resolve time, as for the stores.
        services.TryAddSingleton<PostgresAdminDirectory>();
        services.TryAddSingleton<IAdminUserDirectory>(sp => sp.GetRequiredService<PostgresAdminDirectory>());
        services.TryAddSingleton<IAdminDeviceDirectory>(sp => sp.GetRequiredService<PostgresAdminDirectory>());
        return services;
    }

    /// <summary>
    /// Registers the dev-only owner seed (<see cref="DevOwnerSeed"/>) when <see cref="DevOwnerSeed.DevIssuerEnabledKey"/> is true. The seed
    /// also checks the Development environment when it starts, so with the flag off nothing is registered.
    /// </summary>
    public static IServiceCollection AddBazaarRemoteDevOwnerSeedPostgres(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (DevOwnerSeed.IsEnabled(configuration))
        {
            services.AddHostedService<DevOwnerSeed>();
        }

        return services;
    }
}

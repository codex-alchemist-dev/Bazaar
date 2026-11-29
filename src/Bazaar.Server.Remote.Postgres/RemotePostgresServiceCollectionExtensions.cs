using Bazaar.Server.Components.Remote;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.DependencyInjection;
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
}

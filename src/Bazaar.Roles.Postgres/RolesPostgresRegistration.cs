using Bazaar.Roles.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Roles.Postgres;

public static class RolesPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresRoleStore"/> as <see cref="IRoleStore"/> (TryAdd), on the shared <see cref="NpgsqlDataSource"/>, resolved lazily.
    /// Call it next to <c>AddBazaarRoles</c>; the feature project no longer registers a store itself.
    /// </summary>
    public static IServiceCollection AddBazaarRolesPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRoleStore>(sp => new PostgresRoleStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.SchemaIdentity.Postgres;

public static class SchemaIdentityPostgresServiceCollectionExtensions
{
    /// <summary>Registers the Postgres-backed <see cref="ISchemaIdentityProvider"/>. Needs the host's <c>NpgsqlDataSource</c>.</summary>
    public static IServiceCollection AddBazaarSchemaIdentityPostgres(this IServiceCollection services)
    {
        services.TryAddSingleton<ISchemaIdentityProvider, PostgresSchemaIdentityProvider>();
        return services;
    }
}

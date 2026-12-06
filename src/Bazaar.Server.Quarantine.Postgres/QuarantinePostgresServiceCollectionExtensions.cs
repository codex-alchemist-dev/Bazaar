using Bazaar.Server.Security.Quarantine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Quarantine.Postgres;

/// <summary>Registers the Postgres quarantine store.</summary>
public static class QuarantinePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresQuarantineStore"/> as <see cref="IQuarantineStore"/> (TryAdd, so a caller's own wins). Call it before
    /// anything that registers a fallback store. It needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarQuarantinePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IQuarantineStore, PostgresQuarantineStore>();
        return services;
    }
}

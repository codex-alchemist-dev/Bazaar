using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Identity.Kek.Postgres;

/// <summary>Registers the durable store behind the KEK module's re-wrap port.</summary>
public static class IdentityKekPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresKekRewrapStore"/> as <see cref="IKekRewrapStore"/> (TryAdd), the person-key wraps the KEK
    /// switch moves. Needs an <see cref="NpgsqlDataSource"/> in the container. Data keys of the secret store move through
    /// <c>PostgresSecretScopeKeyRewrapStore</c> (doc 14 "One secret store").
    /// </summary>
    public static IServiceCollection AddBazaarIdentityKekPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IKekRewrapStore>(sp => new PostgresKekRewrapStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Identity.Kek.Postgres;

/// <summary>Registers the durable Soul DEK store behind the KEK module.</summary>
public static class IdentityKekPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresSoulDekStore"/> as <see cref="ISoulDekStore"/> (TryAdd), which the KEK module's
    /// <c>SoulDekService</c> needs. Needs an <see cref="NpgsqlDataSource"/> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarIdentityKekPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ISoulDekStore>(sp => new PostgresSoulDekStore(sp.GetRequiredService<NpgsqlDataSource>()));
        // The custody check at start (doc 03 startup step 4a) walks these two tables.
        // Registered by concrete type: factory descriptors have no ImplementationType, so TryAddEnumerable treats two of them as indistinguishable and throws at start.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKekRewrapStore, PostgresKekRewrapStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKekRewrapStore, PostgresSoulDekRewrapStore>());
        return services;
    }
}

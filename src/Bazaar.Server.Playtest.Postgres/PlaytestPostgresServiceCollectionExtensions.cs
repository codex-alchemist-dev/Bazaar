using Bazaar.Server.Playtest.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Playtest.Postgres;

/// <summary>Binds the Postgres playtest run store. The host must register an <c>NpgsqlDataSource</c> first.</summary>
public static class PlaytestPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the in-memory <c>IPlaytestRunStore</c> default with <see cref="PostgresPlaytestRunStore"/>. Call after
    /// <c>AddBazaarPlaytest</c>: <c>Replace</c> overrides the TryAdd default that <c>AddBazaarPlaytest</c> registered.
    /// </summary>
    public static IServiceCollection AddBazaarPlaytestPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IPlaytestRunStore, PostgresPlaytestRunStore>());
        return services;
    }
}

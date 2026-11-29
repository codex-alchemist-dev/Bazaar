using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Setup.Probes.Postgres;

/// <summary>Composition of the Postgres side of the setup probes.</summary>
public static class SetupProbesPostgresServiceCollectionExtensions
{
    /// <summary>Registers the Postgres server reader the Postgres health probe uses, over the one shared <see cref="NpgsqlDataSource"/>, and resolves to nothing when no data source is registered.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddBazaarSetupProbesPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPostgresServerReader>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource ? new NpgsqlPostgresServerReader(dataSource) : null!);
        return services;
    }
}

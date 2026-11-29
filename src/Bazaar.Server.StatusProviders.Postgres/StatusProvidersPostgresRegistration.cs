using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.StatusProviders;

public static class StatusProvidersPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="PostgresStatusFactsSource"/> as <see cref="IStatusFactsSource"/> (TryAdd). Needs the shared <see cref="NpgsqlDataSource"/> in the container.
    /// The queue and health sources resolve the facts lazily, so a missing provider fails only when the status page reads them.
    /// </summary>
    public static IServiceCollection AddBazaarStatusProvidersPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IStatusFactsSource>(sp => new PostgresStatusFactsSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

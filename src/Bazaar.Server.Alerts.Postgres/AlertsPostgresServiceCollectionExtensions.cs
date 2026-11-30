using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Alerts.Postgres;

/// <summary>Registers the Postgres alert store.</summary>
public static class AlertsPostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="PostgresAlertStore"/> as <see cref="IAlertStore"/> (TryAdd). Needs an <c>NpgsqlDataSource</c> in the container.</summary>
    public static IServiceCollection AddBazaarAlertsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAlertStore>(sp => new PostgresAlertStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

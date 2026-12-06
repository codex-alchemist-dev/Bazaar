using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ExportFramework.Postgres;

/// <summary>Registers the durable export run store.</summary>
public static class ExportFrameworkPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Makes <see cref="PostgresExportRunStore"/> the <see cref="IExportRunStore"/>. It replaces the refusing default the framework
    /// registers with TryAdd, so it works whichever of the two components composed first. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarExportFrameworkPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.RemoveAll<IExportRunStore>();
        services.AddSingleton<IExportRunStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is not null
                ? ActivatorUtilities.CreateInstance<PostgresExportRunStore>(sp)
                : new UnavailableExportRunStore(DatabaseDegradation.Report(sp, "export-framework", "run-store", "Export Framework Postgres")));
        return services;
    }
}

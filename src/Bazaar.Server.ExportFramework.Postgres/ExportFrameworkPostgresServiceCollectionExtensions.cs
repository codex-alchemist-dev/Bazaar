using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ExportFramework.Postgres;

/// <summary>Registers the durable export run store.</summary>
public static class ExportFrameworkPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Makes <see cref="PostgresExportRunStore"/> the <see cref="IExportRunStore"/>. It replaces the process-local default the framework
    /// registers with TryAdd, so it works whichever of the two components composed first. Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarExportFrameworkPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.RemoveAll<IExportRunStore>();
        services.AddSingleton<IExportRunStore, PostgresExportRunStore>();
        return services;
    }
}

using Bazaar.Degradation;
using Bazaar.Server.Components.Backup.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Components.Backup.Postgres;

/// <summary>Registers the durable backup run log.</summary>
public static class BackupPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresBackupRunLog"/> as <see cref="IBackupRunLog"/> (Replace, so it wins over the backup component's refusing
    /// default whichever registers first). With no <c>NpgsqlDataSource</c> the refusing stand-in stays and health names the missing database.
    /// </summary>
    public static IServiceCollection AddBazaarBackupPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IBackupRunLog>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresBackupRunLog(dataSource)
                : new UnavailableBackupRunLog(DatabaseDegradation.Report(sp, BackupComponent.ManifestDefinition.Id, "run-log", "Backup Postgres"))));
        return services;
    }
}

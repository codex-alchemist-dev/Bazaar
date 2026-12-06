using Bazaar.Server.GeneticMemory.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.GeneticMemory.Postgres;

/// <summary>Registers the Postgres review queue for Genetic Memory Transfer.</summary>
public static class GeneticMemoryPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the <see cref="IGmtLedger"/> that <see cref="GeneticMemoryComponent"/> registers with <see cref="PgGmtLedger"/> when an
    /// <c>NpgsqlDataSource</c> is in the container. Without one the Unavailable ledger stays (nothing staged, health names the database).
    /// </summary>
    public static IServiceCollection AddBazaarGeneticMemoryPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IGmtLedger>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgGmtLedger(dataSource)
                : new UnavailableGmtLedger(GeneticMemoryDegradation.Report(sp, "review-queue"))));
        return services;
    }
}

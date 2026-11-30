using Cdax.Jobs;
using Cdax.Jobs.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Jobs.Postgres;

/// <summary>Registers the Postgres job store.</summary>
public static class JobsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresJobStore"/> as the job queue's <see cref="IJobStore"/>. It needs an <see cref="NpgsqlDataSource"/> in the
    /// container, resolved when the store is first used. The host calls this before <c>AddModuleJobs</c>, as it always has.
    /// </summary>
    public static IServiceCollection AddBazaarJobsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IJobStore>(sp => new PostgresJobStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

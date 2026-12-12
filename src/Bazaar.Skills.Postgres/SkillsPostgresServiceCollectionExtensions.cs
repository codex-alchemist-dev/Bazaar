using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Skills.Postgres;

/// <summary>Registers the Postgres store of the Skills module.</summary>
public static class SkillsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresSkillStore"/> as <see cref="ISkillStore"/>, replacing the unavailable default the component adds, so the order
    /// of the two registrations does not matter. Without an <c>NpgsqlDataSource</c> the unavailable stand-in stays and health names the missing database.
    /// </summary>
    public static IServiceCollection AddBazaarSkillsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ISkillStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresSkillStore(dataSource, sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : new UnavailableSkillStore(DatabaseDegradation.Report(sp, SkillsDegradation.Module, "store", "Skills Postgres"))));
        return services;
    }
}

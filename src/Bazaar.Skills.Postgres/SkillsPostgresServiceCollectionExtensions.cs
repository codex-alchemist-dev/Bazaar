using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Skills.Postgres;

/// <summary>Registers the Postgres store of the Skills module.</summary>
public static class SkillsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresSkillStore"/> as <see cref="ISkillStore"/>, replacing the in-memory default the component adds, so the order
    /// of the two registrations does not matter. Without an <c>NpgsqlDataSource</c> the in-memory store stays and approvals last until restart.
    /// </summary>
    public static IServiceCollection AddBazaarSkillsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ISkillStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresSkillStore(dataSource, sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : new InMemorySkillStore(sp.GetService<TimeProvider>() ?? TimeProvider.System)));
        return services;
    }
}

using Bazaar.Server.Memory.Access;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Projects.Postgres;

/// <summary>Registers the Postgres Projects stores (doc 93).</summary>
public static class ProjectsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PgProjectMembership"/> as <see cref="IProjectMembership"/> and <see cref="PgProjectStore"/> as <see cref="IProjectStore"/>
    /// (TryAdd). Both need an <c>NpgsqlDataSource</c>, an <see cref="ITransactionalAuditLog"/> and the <see cref="ProjectsOptions"/> that
    /// <see cref="ProjectsComponent"/> registers in the container.
    /// </summary>
    public static IServiceCollection AddProjectsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProjectMembership>(sp => new PgProjectMembership(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<ProjectsOptions>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IProjectStore>(sp => new PgProjectStore(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<ITransactionalAuditLog>(),
            sp.GetRequiredService<ProjectsOptions>(),
            sp.GetService<TimeProvider>()));
        return services;
    }
}

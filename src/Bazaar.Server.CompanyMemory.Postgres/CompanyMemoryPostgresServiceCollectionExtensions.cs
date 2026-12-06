using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.CompanyMemory.Postgres;

/// <summary>Registers the Postgres decision-link index for Company Memory.</summary>
public static class CompanyMemoryPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the unconfigured <see cref="IDecisionLinkIndex"/> with <see cref="PgDecisionLinkIndex"/> when the container has an
    /// <c>NpgsqlDataSource</c>. Without one the unconfigured index stays (it holds nothing), as the component registers it by default.
    /// </summary>
    public static IServiceCollection AddBazaarCompanyMemoryPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IDecisionLinkIndex>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PgDecisionLinkIndex(dataSource)
                : new UnconfiguredDecisionLinkIndex()));
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Company.Postgres;

/// <summary>Registers the Postgres company profile reader and the two stores. The caller registers the shared <c>NpgsqlDataSource</c>.</summary>
public static class CompanyPostgresServiceCollectionExtensions
{
    /// <summary>Adds the two stores and reader (TryAdd, so a caller's own wins).</summary>
    public static IServiceCollection AddCompanyPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICompanyProfileReader>(sp => new PostgresCompanyProfileReader(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ICompanyProfileStore>(sp => new PostgresCompanyProfileStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IOwnerStore>(sp => new PostgresOwnerStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

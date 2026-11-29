using Bazaar.Server.Souls.Retirement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Souls.Postgres.Retirement;

/// <summary>Dependency-injection registration for durable Soul retirement state.</summary>
public static class RetirementServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresRetirementLedger"/> as <see cref="IRetirementLedger"/> when no ledger has been supplied by the host
    /// (TryAdd). Needs an <c>NpgsqlDataSource</c> in the container. The process-local ledger in the feature project is for tests only.
    /// </summary>
    public static IServiceCollection AddBazaarRetirementLedgerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRetirementLedger, PostgresRetirementLedger>();
        return services;
    }
}

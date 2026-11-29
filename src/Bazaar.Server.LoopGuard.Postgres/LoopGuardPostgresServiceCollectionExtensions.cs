using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.LoopGuard.Postgres;

/// <summary>Postgres composition of the loop-guard trip handling module.</summary>
public static class LoopGuardPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresGuardEventStore"/> as <see cref="IGuardEventStore"/> unless the host already set one. The host
    /// must register an <c>NpgsqlDataSource</c> first.
    /// </summary>
    public static IServiceCollection AddBazaarLoopGuardPostgres(this IServiceCollection services)
    {
        services.TryAddSingleton<IGuardEventStore, PostgresGuardEventStore>();
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Walkthrough.Postgres;

/// <summary>Registers the durable walkthrough preference store.</summary>
public static class WalkthroughPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the walkthrough's in-memory <see cref="IWalkthroughPrefsStore"/> with <see cref="PostgresWalkthroughPrefsStore"/> when an
    /// <c>NpgsqlDataSource</c> is in the container, checked at resolution time so the call order does not matter. Without a data source the
    /// in-memory store stays (a restart forgets it), as the walkthrough component always did.
    /// </summary>
    public static IServiceCollection AddBazaarWalkthroughPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IWalkthroughPrefsStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresWalkthroughPrefsStore(dataSource)
                : new InMemoryWalkthroughPrefsStore()));
        return services;
    }
}

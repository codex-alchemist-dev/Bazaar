using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Walkthrough.Postgres;

/// <summary>Registers the durable walkthrough preference store.</summary>
public static class WalkthroughPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the walkthrough's refusing <see cref="IWalkthroughPrefsStore"/> with <see cref="PostgresWalkthroughPrefsStore"/> when an
    /// <c>NpgsqlDataSource</c> is in the container, checked at resolution time so the call order does not matter. Without a data source the
    /// refusing stand-in is registered and health names the missing database (owner, 2026-12-06).
    /// </summary>
    public static IServiceCollection AddBazaarWalkthroughPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IWalkthroughPrefsStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is { } dataSource
                ? new PostgresWalkthroughPrefsStore(dataSource)
                : new UnavailableWalkthroughPrefsStore(DatabaseDegradation.Report(sp, WalkthroughComponent.ManifestDefinition.Id, "prefs-store", "Walkthrough Postgres"))));
        return services;
    }

    /// <summary>
    /// Registers the reader of the first-run seed markers and the first chat's authorship over the shared PostgreSQL data source (TryAdd).
    /// Needs a <c>NpgsqlDataSource</c> in the container, resolved on first use.
    /// </summary>
    public static IServiceCollection AddBazaarWalkthroughFirstRunSeedPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IFirstRunSeedReader>(sp => new PostgresFirstRunSeedReader(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

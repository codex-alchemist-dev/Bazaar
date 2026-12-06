using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.TimeMachine.Postgres;

/// <summary>Registers the Postgres stores of the Time Machine module.</summary>
public static class TimeMachinePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="PostgresForkLinkStore"/> as <see cref="IForkLinkStore"/>, replacing the refusing default (with no data source the stand-in stays and health names the missing database), and
    /// <see cref="PostgresReplayMarkerSource"/> as <see cref="IReplayMarkerSource"/> (TryAdd, so a source the host registered wins).
    /// The host must register an <c>NpgsqlDataSource</c> first. Call before or after <c>AddBazaarTimeMachine</c>; both resolve at first use.
    /// </summary>
    public static IServiceCollection AddBazaarTimeMachinePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IForkLinkStore>(sp =>
            sp.GetService<NpgsqlDataSource>() is not null
                ? ActivatorUtilities.CreateInstance<PostgresForkLinkStore>(sp)
                : new UnavailableForkLinkStore(DatabaseDegradation.Report(sp, "time-machine", "fork-links", "Time Machine Postgres"))));
        services.TryAddSingleton<IReplayMarkerSource>(sp => new PostgresReplayMarkerSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.TimeMachine.Postgres;

/// <summary>Registers the Postgres stores of the Time Machine module.</summary>
public static class TimeMachinePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="PostgresForkLinkStore"/> as <see cref="IForkLinkStore"/>, replacing the in-memory default, and
    /// <see cref="PostgresReplayMarkerSource"/> as <see cref="IReplayMarkerSource"/> (TryAdd, so a source the host registered wins).
    /// The host must register an <c>NpgsqlDataSource</c> first. Call before or after <c>AddBazaarTimeMachine</c>; both resolve at first use.
    /// </summary>
    public static IServiceCollection AddBazaarTimeMachinePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IForkLinkStore, PostgresForkLinkStore>());
        services.TryAddSingleton<IReplayMarkerSource>(sp => new PostgresReplayMarkerSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

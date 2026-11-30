using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Lucky.Postgres;

/// <summary>Registers the Lucky Postgres adapters. The host calls this when the Lucky module is enabled.</summary>
public static class LuckyPostgresRegistration
{
    /// <summary>
    /// Registers <see cref="ILuckyRunStore"/>, <see cref="ILuckyOptInStore"/> and <see cref="ILuckyCandidateSource"/> over the shared
    /// <see cref="NpgsqlDataSource"/>. <c>TryAdd</c>, so a host or test can replace any of them. The run sink
    /// (<see cref="ILuckyRunSink"/>) is not registered here: it needs the Kanban task service, which lives outside this module's
    /// reach, so the host still supplies it.
    /// </summary>
    public static IServiceCollection AddBazaarLuckyPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ILuckyRunStore>(sp => new PgLuckyRunStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ILuckyOptInStore>(sp => new PgLuckyOptInStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ILuckyCandidateSource>(sp => new PgLuckyCandidateSource(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

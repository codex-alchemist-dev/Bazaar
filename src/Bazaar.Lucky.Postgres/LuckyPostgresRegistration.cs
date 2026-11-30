using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Lucky.Postgres;

/// <summary>Registers the Lucky Postgres adapters. The host calls this when the Lucky module is enabled.</summary>
public static class LuckyPostgresRegistration
{
    /// <summary>
    /// Registers the Lucky Postgres adapters over the shared <see cref="NpgsqlDataSource"/>: <see cref="ILuckyRunStore"/>,
    /// <see cref="ILuckyOptInStore"/>, <see cref="ILuckyCandidateSource"/> and the <see cref="ILuckyRunSink"/>. The sink needs
    /// <see cref="Bazaar.Server.Gc.Create.IGcEnsurer"/>, <c>IGcLogWriter</c>, <c>IGcBodyCodec</c> and <c>IInboxStore</c> in the
    /// container. It takes an optional <see cref="ILuckyCardWriter"/> (the Kanban bridge): without one, cards are skipped.
    /// <c>TryAdd</c>, so a host or test can replace any of them.
    /// </summary>
    public static IServiceCollection AddBazaarLuckyPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ILuckyRunStore>(sp => new PgLuckyRunStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ILuckyOptInStore>(sp => new PgLuckyOptInStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<ILuckyCandidateSource>(sp => new PgLuckyCandidateSource(sp.GetRequiredService<NpgsqlDataSource>()));
        // The run sink opens a GC and wakes agents through their inbox. lucky-postgres depends on both modules, and health lists the need.
        services.AddDegradationNeed("lucky-postgres", "run-sink", typeof(Bazaar.Server.Agents.Data.IInboxStore));
        services.TryAddSingleton<ILuckyRunSink>(sp => new PgLuckyRunSink(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Create.IGcEnsurer>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Write.IGcLogWriter>(),
            sp.GetRequiredService<Bazaar.Server.Gc.Body.IGcBodyCodec>(),
            sp.GetRequiredService<Bazaar.Server.Agents.Data.IInboxStore>(),
            sp.GetService<ILuckyCardWriter>()));
        return services;
    }
}

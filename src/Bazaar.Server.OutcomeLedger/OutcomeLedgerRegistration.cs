using Bazaar.Server.OutcomeLedger.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OutcomeLedger;

/// <summary>Composition of the outcome ledger module.</summary>
public static class OutcomeLedgerRegistration
{
    /// <summary>
    /// Registers the recorder. The store defaults to in-memory; a database provider replaces it (the Postgres provider is
    /// <c>AddOutcomeLedgerPostgres</c> in Bazaar.Server.OutcomeLedger.Postgres). Register <see cref="IOutcomeListener"/>s
    /// (for example the ward watcher adapter) before resolving it.
    /// </summary>
    public static IServiceCollection AddBazaarOutcomeLedger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new OutcomeWeights());
        services.TryAddKeyedSingleton<IOutcomeLedgerStore, InMemoryOutcomeLedgerStore>(OutcomeLedgerStoreKeys.InMemory);
        services.TryAddSingleton<IOutcomeLedgerStore>(sp => sp.GetRequiredKeyedService<IOutcomeLedgerStore>(OutcomeLedgerStoreKeys.InMemory));
        services.TryAddSingleton<IOutcomeRecorder>(sp => new OutcomeRecorder(
            sp.GetRequiredService<IOutcomeLedgerStore>(),
            sp.GetRequiredService<OutcomeWeights>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetServices<IOutcomeListener>()));
        return services;
    }
}

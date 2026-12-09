using Bazaar.OfflineSync;
using Bazaar.Server.OfflineSync.Rules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.OfflineSync;

/// <summary>Registration for the offline sync server module.</summary>
public static class OfflineSyncModule
{
    /// <summary>The component id of this module.</summary>
    public const string ComponentId = "offline-sync";

    /// <summary>
    /// Registers the batch processor and the default store, audit and clock (each only if not already registered). The store, audit and write scope default to fail-closed Unavailable stand-ins (no in-memory fallback, owner 2026-12-06); the Postgres provider replaces them.
    /// Merge rules are taken from every registered <see cref="IOfflineMergeRule"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddBazaarOfflineSync(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<OfflineSyncOptions>();
        services.TryAddSingleton<IOfflineSyncStore>(sp => new UnavailableOfflineSyncStore(OfflineSyncDegradation.Report(sp, "store")));
        services.TryAddSingleton<IOfflineMergeAudit>(sp => new UnavailableOfflineMergeAudit(OfflineSyncDegradation.Report(sp, "merge-audit")));
        services.TryAddSingleton<IOfflineClock, SystemOfflineClock>();
        services.TryAddSingleton<IOfflineWriteScopeFactory>(sp => new UnavailableOfflineWriteScopeFactory(OfflineSyncDegradation.Report(sp, "write-scope")));
        services.TryAddSingleton<OfflineSyncProcessor>(static sp => new OfflineSyncProcessor(
            OfflineMergeRuleSources.ResolveAll(sp),
            sp.GetRequiredService<IOfflineSyncStore>(),
            sp.GetRequiredService<IOfflineMergeAudit>(),
            sp.GetRequiredService<IOfflineClock>(),
            sp.GetRequiredService<OfflineSyncOptions>(),
            sp.GetRequiredService<IOfflineWriteScopeFactory>()));
        return services;
    }
}

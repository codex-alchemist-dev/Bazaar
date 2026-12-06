using Bazaar.Server.Security.Budgets;
using Bazaar.Server.Security.Budgets.Postgres;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.KillSwitch.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Security;

/// <summary>The Postgres stores for the kill switch stops, the contained-agent set and the token spend log (doc 15, "Audit log and kill switch").</summary>
public static class SafetyStatePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Postgres kill switch state, containment state and token budget stores over the shared <see cref="NpgsqlDataSource"/>.
    /// TryAdd, so a store registered first is kept. With no data source each one resolves to its fail-closed Unavailable stand-in and
    /// health names the missing database (owner, 2026-12-06): effects are denied, contained agents stay contained, budget consumption
    /// is denied. Resolution never throws.
    /// </summary>
    public static IServiceCollection AddBazaarSafetyStatePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IKillSwitchStateStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresKillSwitchStateStore(dataSource)
            : new UnavailableKillSwitchStateStore(SafetyStoreDegradation.Report(sp, "kill-switch-state")));
        services.TryAddSingleton<IContainmentStateStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresContainmentStateStore(dataSource)
            : new UnavailableContainmentStateStore(SafetyStoreDegradation.Report(sp, "containment-state")));
        services.TryAddSingleton<ITokenBudgetStore>(sp => sp.GetService<NpgsqlDataSource>() is { } dataSource
            ? new PostgresTokenBudgetStore(dataSource)
            : new UnavailableTokenBudgetStore(SafetyStoreDegradation.Report(sp, "token-budget")));
        return services;
    }
}

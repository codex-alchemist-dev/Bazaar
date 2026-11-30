using Bazaar.Server.Security.Audit;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.ResourceLedger.Postgres;

/// <summary>Registers the durable resource ledger.</summary>
public static class ResourceLedgerPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers one <see cref="PostgresResourceLedger"/> as both <see cref="IResourceLedger"/> and <see cref="IResourceLedgerAdmin"/>.
    /// Needs an <c>NpgsqlDataSource</c> in the container. The policy comes from the settings store when there is one, else the shipped
    /// defaults. Force release stays refused until the host registers an <see cref="IForceReleaseGate"/> (the owner gate).
    /// </summary>
    public static IServiceCollection AddBazaarResourceLedgerPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ILedgerPolicySource>(sp =>
            sp.GetService<ISettingStore>() is { } settings ? new SettingsLedgerPolicy(settings) : new FixedLedgerPolicy());
        services.TryAddSingleton(sp => new PostgresResourceLedger(
            sp.GetRequiredService<NpgsqlDataSource>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILedgerPolicySource>(),
            sp.GetService<IAuditLog>(),
            sp.GetServices<ILeaseHolder>(),
            sp.GetService<IForceReleaseGate>()));
        services.TryAddSingleton<IResourceLedger>(sp => sp.GetRequiredService<PostgresResourceLedger>());
        services.TryAddSingleton<IResourceLedgerAdmin>(sp => sp.GetRequiredService<PostgresResourceLedger>());
        return services;
    }
}

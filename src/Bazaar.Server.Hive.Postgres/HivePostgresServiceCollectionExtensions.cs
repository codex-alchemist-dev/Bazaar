using System.Data.Common;
using Bazaar.Server.Hive.Settings;
using Bazaar.Server.ReadAudit.Npgsql;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Hive.Postgres;

/// <summary>Registers the Postgres Hive grant store and copy ledger (doc 25, doc 08 section 6).</summary>
public static class HivePostgresServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the in-memory defaults that <c>HiveComponent</c> registers with the Postgres stores. The settings store still wins over
    /// Postgres for the grant matrix (doc 08 settings table). With no data source the in-memory stores stay in place. The stores read
    /// through the <see cref="AuditedDbDataSource"/> when the read-audit component registered one (doc 48 section 5.1).
    /// </summary>
    public static IServiceCollection AddBazaarHivePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Replace, not TryAdd: the component registers its in-memory defaults with TryAdd, and these must win over them.
        services.Replace(ServiceDescriptor.Singleton<IHiveGrantStore>(sp =>
            sp.GetService<ISettingStore>() is { } settings
                ? new SettingsHiveGrantStore(settings)
                : ReadSource(sp) is { } dataSource
                    ? new PgHiveGrantStore(dataSource)
                    : new InMemoryHiveGrantStore()));
        services.Replace(ServiceDescriptor.Singleton<IHiveCopyLedger>(sp =>
            ReadSource(sp) is { } dataSource
                ? new PgHiveLedger(dataSource)
                : new InMemoryHiveCopyLedger()));
        return services;
    }

    /// <summary>The audited source when registered, else the raw one, else null (no database).</summary>
    private static DbDataSource? ReadSource(IServiceProvider sp) =>
        sp.GetService<AuditedDbDataSource>() ?? (DbDataSource?)sp.GetService<NpgsqlDataSource>();
}

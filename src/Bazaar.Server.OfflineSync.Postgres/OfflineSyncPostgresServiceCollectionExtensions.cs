using System.Reflection;
using Bazaar.OfflineSync;
using Bazaar.Server.OfflineSync.Rules;
using Bazaar.Server.Security.Audit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.OfflineSync.Postgres;

/// <summary>Registers the durable offline sync store and merge state.</summary>
public static class OfflineSyncPostgresServiceCollectionExtensions
{
    /// <summary>
    /// The assembly that embeds this module's migrations under <c>Sql/components/offline_sync</c>, for the host's migration source.
    /// </summary>
    public static Assembly MigrationAssembly => typeof(PostgresOfflineSyncStore).Assembly;

    /// <summary>
    /// Registers the offline sync module and replaces its in-memory defaults (store, audit, write scope) with Postgres ones, and
    /// registers the Postgres merge states and review sink for the rules. The host must register one shared
    /// <see cref="NpgsqlDataSource"/>. Order does not matter: replacements win whether this runs before or after
    /// <c>AddBazaarOfflineSync</c>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddBazaarOfflineSyncPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddBazaarOfflineSync();
        services.Replace(ServiceDescriptor.Singleton<IOfflineSyncStore>(static sp => sp.GetService<NpgsqlDataSource>() is { } ds ? new PostgresOfflineSyncStore(ds) : new UnavailableOfflineSyncStore(OfflineSyncDegradation.Report(sp, "store"))));
        services.Replace(ServiceDescriptor.Singleton<IOfflineMergeAudit>(static sp => sp.GetService<NpgsqlDataSource>() is { } ds ? new PostgresOfflineMergeAudit(ds, sp.GetService<ITransactionalAuditLog>(), sp.GetService<TimeProvider>()) : new UnavailableOfflineMergeAudit(OfflineSyncDegradation.Report(sp, "merge-audit"))));
        services.Replace(ServiceDescriptor.Singleton<IOfflineWriteScopeFactory>(static sp => sp.GetService<NpgsqlDataSource>() is { } ds ? new PostgresOfflineWriteScopeFactory(ds) : new UnavailableOfflineWriteScopeFactory(OfflineSyncDegradation.Report(sp, "write-scope"))));
        services.Replace(ServiceDescriptor.Singleton<IReviewSink>(static sp => new PostgresReviewSink(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IGcAppendState>(static sp => new PostgresGcAppendState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IGcEditState>(static sp => new PostgresGcEditState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IKanbanFieldState>(static sp => new PostgresKanbanFieldState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IKanbanEdgeState>(static sp => new PostgresKanbanEdgeState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<ILastWriterWinsState>(static sp => new PostgresLastWriterWinsState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IAttachmentState>(static sp => new PostgresAttachmentState(sp.GetRequiredService<NpgsqlDataSource>())));
        services.Replace(ServiceDescriptor.Singleton<IAuditActionSink>(static sp => new PostgresAuditActionSink(sp.GetRequiredService<NpgsqlDataSource>())));

        // The rules over the Postgres states (doc 56 section 5). Sources, not rules, so a host with no data source simply has none
        // and the batch stays fail-closed (503) through the Unavailable store.
        services.AddOfflineMergeRuleSource(static sp => sp.GetService<NpgsqlDataSource>() is not null && sp.GetService<IGcAppendState>() is { } s ? new GcMessageRule(s) : null);
        services.AddOfflineMergeRuleSource(static sp => sp.GetService<NpgsqlDataSource>() is not null && sp.GetService<IGcEditState>() is { } s ? new GcMessageEditRule(s) : null);
        services.AddOfflineMergeRuleSource(static sp => sp.GetService<NpgsqlDataSource>() is not null && sp.GetService<IKanbanEdgeState>() is { } s && sp.GetService<IReviewSink>() is { } r ? new KanbanEdgeRule(s, r) : null);
        services.AddOfflineMergeRuleSource(static sp => sp.GetService<NpgsqlDataSource>() is not null && sp.GetService<ILastWriterWinsState>() is { } s ? new ConstellationPositionRule(s) : null);
        services.AddOfflineMergeRuleSource(static sp => sp.GetService<NpgsqlDataSource>() is not null && sp.GetService<IAttachmentState>() is { } s ? new AttachmentRule(s) : null);
        services.AddOfflineMergeRuleSource(static sp => sp.GetService<NpgsqlDataSource>() is not null && sp.GetService<IAuditActionSink>() is { } s ? new AuditActionRule(s) : null);
        return services;
    }
}

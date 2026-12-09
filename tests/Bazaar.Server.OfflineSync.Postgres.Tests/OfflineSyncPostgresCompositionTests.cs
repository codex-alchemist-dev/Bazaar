using Bazaar.OfflineSync;
using Bazaar.Server.OfflineSync.Rules;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.OfflineSync.Postgres.Tests;

/// <summary>The Postgres provider component composes the durable parts itself; with no data source the batch stays fail-closed (doc 56 section 9).</summary>
public sealed class OfflineSyncPostgresCompositionTests
{
    private static IConfiguration Config() => new ConfigurationBuilder().Build();

    [Fact]
    public void Component_replaces_the_unavailable_parts_with_the_postgres_ones()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=bazaar");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        new OfflineSyncComponent().AddServices(services, Config());
        new OfflineSyncPostgresComponent().AddServices(services, Config());
        using var sp = services.BuildServiceProvider();

        Assert.IsType<PostgresOfflineSyncStore>(sp.GetRequiredService<IOfflineSyncStore>());
        Assert.IsType<PostgresOfflineMergeAudit>(sp.GetRequiredService<IOfflineMergeAudit>());
        Assert.IsType<PostgresOfflineWriteScopeFactory>(sp.GetRequiredService<IOfflineWriteScopeFactory>());
        var classes = OfflineMergeRuleSources.ResolveAll(sp).Select(static r => r.DataClass).ToHashSet();
        Assert.Superset(
            new HashSet<OfflineDataClass>
            {
                OfflineDataClass.GcMessage, OfflineDataClass.GcMessageEdit, OfflineDataClass.KanbanEdge,
                OfflineDataClass.ConstellationPosition, OfflineDataClass.Attachment, OfflineDataClass.AuditAction,
            },
            classes);
    }

    [Fact]
    public void Component_without_a_data_source_keeps_the_fail_closed_parts_and_no_rules()
    {
        var services = new ServiceCollection();
        new OfflineSyncComponent().AddServices(services, Config());
        new OfflineSyncPostgresComponent().AddServices(services, Config());
        using var sp = services.BuildServiceProvider();

        Assert.IsType<Bazaar.Server.OfflineSync.UnavailableOfflineSyncStore>(sp.GetRequiredService<IOfflineSyncStore>());
        Assert.IsType<Bazaar.Server.OfflineSync.UnavailableOfflineMergeAudit>(sp.GetRequiredService<IOfflineMergeAudit>());
        Assert.Empty(OfflineMergeRuleSources.ResolveAll(sp));
    }
}

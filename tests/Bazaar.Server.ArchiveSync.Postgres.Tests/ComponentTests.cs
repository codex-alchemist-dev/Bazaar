using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.ArchiveSync.Postgres.Tests;

/// <summary>The provider's manifest and registration. No database is needed: a data source is built but never opened.</summary>
public sealed class ComponentTests
{
    [Fact]
    public void The_manifest_is_an_optional_provider_of_the_archive_sync_module()
    {
        var m = ArchiveSyncPostgresComponent.ManifestDefinition;
        Assert.Equal("archive-sync-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["archive-sync"], m.DependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_provider_ships_no_sql_of_its_own()
    {
        var sql = typeof(ArchiveSyncPostgresComponent).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal));

        Assert.Empty(sql);
    }

    [Fact]
    public void The_postgres_stores_replace_the_unbound_defaults_when_registered_first()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused"));
        services.AddBazaarArchiveSyncPostgres();
        ArchiveSyncComponent.AddBazaarArchiveSync(services);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresArchiveTargetStore>(provider.GetRequiredService<IArchiveTargetStore>());
        Assert.IsType<PostgresSyncCursorStore>(provider.GetRequiredService<ISyncCursorStore>());
        Assert.IsType<PostgresArchiveManifestStore>(provider.GetRequiredService<IArchiveManifestStore>());
        Assert.IsType<PostgresArchiveSnapshotMap>(provider.GetRequiredService<IArchiveSnapshotMap>());
    }

    [Fact]
    public void Without_the_provider_the_stores_still_fail_closed()
    {
        var services = new ServiceCollection();
        ArchiveSyncComponent.AddBazaarArchiveSync(services);

        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IArchiveTargetStore>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ISyncCursorStore>());
    }
}

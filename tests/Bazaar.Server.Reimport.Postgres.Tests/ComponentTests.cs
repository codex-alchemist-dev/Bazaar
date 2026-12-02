using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Reimport.Postgres.Tests;

/// <summary>The provider's manifest and registration. No database is needed: a data source is built but never opened.</summary>
public sealed class ComponentTests
{
    [Fact]
    public void The_manifest_is_an_optional_provider_of_the_reimport_module()
    {
        var m = ReimportPostgresComponent.ManifestDefinition;
        Assert.Equal("reimport-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["reimport"], m.DependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_provider_ships_no_sql_of_its_own()
    {
        var sql = typeof(ReimportPostgresComponent).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal));

        Assert.Empty(sql);
    }

    [Fact]
    public void The_postgres_stores_replace_the_unbound_defaults_when_registered_first()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused"));
        services.AddBazaarReimportPostgres();
        ReimportComponent.AddBazaarReimport(services);

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresSnapshotStore>(provider.GetRequiredService<ISnapshotStore>());
        Assert.IsType<PostgresReimportSessionStore>(provider.GetRequiredService<IReimportSessionStore>());
    }

    [Fact]
    public void Without_the_provider_the_stores_still_fail_closed()
    {
        var services = new ServiceCollection();
        ReimportComponent.AddBazaarReimport(services);

        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ISnapshotStore>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IReimportSessionStore>());
    }
}

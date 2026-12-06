using Cdax.Core;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Narrative.Postgres.Tests;

/// <summary>The provider's manifest, registration and the append-only shape of the store. No database is needed.</summary>
public sealed class ComponentTests
{
    [Fact]
    public void The_manifest_is_an_optional_provider_of_the_narrative_module()
    {
        var m = NarrativePostgresComponent.ManifestDefinition;
        Assert.Equal("narrative-postgres", m.Id);
        Assert.Equal(ComponentKind.Provider, m.Kind);
        Assert.True(m.EnabledByDefault);
        Assert.Empty(m.DependsOn);
        Assert.Equal(["narrative"], m.SoftDependsOn);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_provider_ships_no_sql_of_its_own()
    {
        var sql = typeof(NarrativePostgresComponent).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal));

        Assert.Empty(sql);
    }

    [Fact]
    public void The_store_offers_no_update_and_no_delete()
    {
        var names = typeof(PostgresNarrativeStore).GetMethods().Where(m => m.DeclaringType == typeof(PostgresNarrativeStore)).Select(m => m.Name);

        Assert.DoesNotContain(names, n => n.Contains("Update", StringComparison.Ordinal) || n.Contains("Delete", StringComparison.Ordinal) || n.Contains("Remove", StringComparison.Ordinal));
    }

    [Fact]
    public void The_postgres_store_wins_over_the_in_process_default_when_registered_first()
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused"));
        services.AddBazaarNarrativePostgres();
        new NarrativeComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresNarrativeStore>(provider.GetRequiredService<INarrativeStore>());
    }
}

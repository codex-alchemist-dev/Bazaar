using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Playtest.Postgres;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Playtest.Tests;

/// <summary>Container wiring only: no connection is opened, so these run without a database.</summary>
public sealed class PlaytestPostgresRegistrationTests
{
    [Fact]
    public void Without_the_postgres_binding_the_run_store_fails_closed()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarPlaytest();
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPlaytestRunStore>());
        Assert.Contains("IPlaytestRunStore", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_postgres_component_is_a_provider_that_binds_the_store_after_the_feature()
    {
        Assert.Equal("playtest-postgres", PlaytestPostgresComponent.ManifestDefinition.Id);
        Assert.Equal(ComponentKind.Provider, PlaytestPostgresComponent.ManifestDefinition.Kind);
        Assert.Equal(["playtest"], PlaytestPostgresComponent.ManifestDefinition.DependsOn);
    }

    [Fact]
    public void The_postgres_component_binds_the_store_over_the_fail_closed_default()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        new PlaytestComponent().AddServices(services, new ConfigurationBuilder().Build());
        new PlaytestPostgresComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresPlaytestRunStore>(provider.GetRequiredService<IPlaytestRunStore>());
        Assert.Single(services, d => d.ServiceType == typeof(IPlaytestRunStore));
    }

    [Fact]
    public void Without_a_headless_host_the_runner_fails_closed_at_resolve_time()
    {
        var services = new ServiceCollection();
        new PlaytestComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var ex = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPlaytestRunner>());
        Assert.Contains("IEngineHeadlessHost", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Postgres_binding_replaces_the_in_memory_default_after_add_bazaar_playtest()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarPlaytest();
        services.AddBazaarPlaytestPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresPlaytestRunStore>(provider.GetRequiredService<IPlaytestRunStore>());
        Assert.Single(services, d => d.ServiceType == typeof(IPlaytestRunStore));
    }
}

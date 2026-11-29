using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Playtest.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Playtest.Tests;

/// <summary>Container wiring only: no connection is opened, so these run without a database.</summary>
public sealed class PlaytestPostgresRegistrationTests
{
    [Fact]
    public void Without_the_postgres_binding_the_run_store_stays_in_memory()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarPlaytest();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<InMemoryPlaytestRunStore>(provider.GetRequiredService<IPlaytestRunStore>());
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

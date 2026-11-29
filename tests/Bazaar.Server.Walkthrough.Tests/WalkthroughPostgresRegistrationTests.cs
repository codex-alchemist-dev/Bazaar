using Bazaar.Server.Walkthrough.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Walkthrough.Tests;

/// <summary>The Postgres provider swaps the store only when a data source exists. No database is needed: the source never connects here.</summary>
public sealed class WalkthroughPostgresRegistrationTests
{
    [Fact]
    public void Without_a_data_source_the_in_memory_store_stays()
    {
        var services = new ServiceCollection();
        new WalkthroughComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarWalkthroughPostgres();

        using var provider = services.BuildServiceProvider();
        Assert.IsType<InMemoryWalkthroughPrefsStore>(provider.GetRequiredService<IWalkthroughPrefsStore>());
    }

    [Fact]
    public void With_a_data_source_the_postgres_store_replaces_the_default_component_first()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        new WalkthroughComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarWalkthroughPostgres();
        services.AddSingleton(dataSource);

        using var provider = services.BuildServiceProvider();
        Assert.IsType<PostgresWalkthroughPrefsStore>(provider.GetRequiredService<IWalkthroughPrefsStore>());
    }

    [Fact]
    public void With_a_data_source_the_postgres_store_replaces_the_default_provider_first()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarWalkthroughPostgres();
        new WalkthroughComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        Assert.IsType<PostgresWalkthroughPrefsStore>(provider.GetRequiredService<IWalkthroughPrefsStore>());
    }
}

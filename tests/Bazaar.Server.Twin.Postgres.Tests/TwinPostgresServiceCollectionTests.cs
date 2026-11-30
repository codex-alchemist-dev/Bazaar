using Bazaar.Server.Twin.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Twin.Postgres.Tests;

/// <summary>The Postgres registration picks the fact store from the container, without connecting to a database.</summary>
public sealed class TwinPostgresServiceCollectionTests
{
    [Fact]
    public void Without_a_data_source_resolving_the_store_fails_closed()
    {
        var services = new ServiceCollection();
        services.AddBazaarTwinPostgres();
        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ITwinFactStore>());
    }

    [Fact]
    public async Task With_a_data_source_the_store_is_the_Postgres_one_and_stays_a_singleton()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarTwinPostgres();
        using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<ITwinFactStore>();
        Assert.IsType<PgTwinFactStore>(store);
        Assert.Same(store, provider.GetRequiredService<ITwinFactStore>());
    }
}

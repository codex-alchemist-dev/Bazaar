using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.ColumnSeal.Tests;

/// <summary>The Postgres module's registration, checked without a database: the component registers no store, the Postgres module does.</summary>
public sealed class ColumnSealPostgresRegistrationTests
{
    [Fact]
    public void Component_registers_no_store_and_the_postgres_module_supplies_the_postgres_store()
    {
        using var fx = new SealFixture();
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IKekProvider>(fx.Kek);
        services.AddSingleton(dataSource);
        new ColumnSealComponent().AddServices(services, configuration);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IColumnDekStore));

        services.AddBazaarColumnSealPostgres(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresColumnDekStore>(provider.GetRequiredService<IColumnDekStore>());
        Assert.IsType<ColumnSealer>(provider.GetRequiredService<IColumnSealer>());
        Assert.IsType<BlindIndexer>(provider.GetRequiredService<IBlindIndexer>());
    }

    [Fact]
    public void Postgres_module_keeps_an_existing_store_registration()
    {
        using var fx = new SealFixture();
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        var services = new ServiceCollection();
        services.AddSingleton<IKekProvider>(fx.Kek);
        services.AddSingleton(dataSource);
        services.AddSingleton<IColumnDekStore>(fx.Store);

        services.AddBazaarColumnSealPostgres(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.Same(fx.Store, provider.GetRequiredService<IColumnDekStore>());
    }

    [Fact]
    public void Invalid_cache_size_is_rejected_at_registration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ColumnSealComponent.CacheSizeKey] = "0" })
            .Build();

        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddBazaarColumnSealPostgres(configuration));
        Assert.Contains(ColumnSealComponent.CacheSizeKey, ex.Message, StringComparison.Ordinal);
    }
}

using Bazaar.Server.Health.Postgres;
using Bazaar.Server.Knowledge.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Health.Tests;

/// <summary>Which store the Postgres registration picks. No database is contacted: the data source is only constructed.</summary>
public class HealthPostgresRegistrationTests
{
    private static NpgsqlDataSource DataSource() =>
        NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused;Password=unused");

    [Fact]
    public void Without_a_data_source_the_stores_stay_in_memory()
    {
        var services = new ServiceCollection().AddBazaarHealth().AddBazaarHealthPostgres();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<InMemoryMetricStore>(sp.GetRequiredService<IMetricStore>());
        Assert.IsType<InMemoryHealthReportStore>(sp.GetRequiredService<IHealthReportStore>());
    }

    [Fact]
    public void With_a_data_source_after_the_feature_the_stores_are_postgres()
    {
        using var dataSource = DataSource();
        var services = new ServiceCollection().AddBazaarHealth().AddBazaarHealthPostgres();
        services.AddSingleton(dataSource);
        using var sp = services.BuildServiceProvider();

        Assert.IsType<PgMetricStore>(sp.GetRequiredService<IMetricStore>());
        Assert.IsType<PgHealthReportStore>(sp.GetRequiredService<IHealthReportStore>());
    }

    [Fact]
    public void Postgres_registration_before_the_feature_still_yields_postgres_stores()
    {
        using var dataSource = DataSource();
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarHealthPostgres().AddBazaarHealth();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<PgMetricStore>(sp.GetRequiredService<IMetricStore>());
        Assert.IsType<PgHealthReportStore>(sp.GetRequiredService<IHealthReportStore>());
    }

    [Fact]
    public void A_store_the_host_registered_first_is_not_replaced()
    {
        using var dataSource = DataSource();
        var substitute = new InMemoryMetricStore();
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<IMetricStore>(substitute);
        services.AddBazaarHealth().AddBazaarHealthPostgres();
        using var sp = services.BuildServiceProvider();

        Assert.Same(substitute, sp.GetRequiredService<IMetricStore>());
        Assert.IsType<PgHealthReportStore>(sp.GetRequiredService<IHealthReportStore>());
    }
}

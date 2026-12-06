using Bazaar.Degradation;
using Bazaar.Server.Health.Postgres;
using Bazaar.Server.Health.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Health.Tests;

/// <summary>Which store the Postgres registration picks. No database is contacted: the data source is only constructed.</summary>
public class HealthPostgresRegistrationTests
{
    private static NpgsqlDataSource DataSource() =>
        NpgsqlDataSource.Create("Host=localhost;Database=unused;Username=unused;Password=unused");

    [Fact]
    public async Task Without_a_data_source_the_stores_are_unavailable_and_health_names_the_gap()
    {
        var parts = new RecordingParts();
        var services = new ServiceCollection().AddBazaarHealth().AddBazaarHealthPostgres();
        services.AddSingleton<IDegradedParts>(parts);
        using var sp = services.BuildServiceProvider();

        var metrics = Assert.IsType<UnavailableMetricStore>(sp.GetRequiredService<IMetricStore>());
        var reports = Assert.IsType<UnavailableHealthReportStore>(sp.GetRequiredService<IHealthReportStore>());
        var day = new DateOnly(2026, 12, 6);

        Assert.Empty(await metrics.QueryAsync("p", "m", day, day, TestContext.Current.CancellationToken));
        Assert.Empty(await reports.ListAsync("p", day, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() => metrics.UpsertAsync([], TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() =>
            reports.PutAsync(new HealthReport("p", "coverage", "t", day, "s", "{}"), TestContext.Current.CancellationToken));
        Assert.Contains("health:metric-store", parts.Names);
        Assert.Contains("health:report-store", parts.Names);
    }

    private sealed class RecordingParts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string module, string part, IReadOnlyList<string> missing) => Names.Add(module + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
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

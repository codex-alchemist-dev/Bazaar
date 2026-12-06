using Bazaar.Degradation;
using Bazaar.Server.Walkthrough.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Walkthrough.Tests;

/// <summary>The Postgres provider swaps the store only when a data source exists. No database is needed: the source never connects here.</summary>
public sealed class WalkthroughPostgresRegistrationTests
{
    [Fact]
    public async Task Without_a_data_source_the_store_refuses_and_health_names_the_database()
    {
        var degraded = new RecordingParts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(degraded);
        new WalkthroughComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddBazaarWalkthroughPostgres();

        using var provider = services.BuildServiceProvider();
        var store = Assert.IsType<UnavailableWalkthroughPrefsStore>(provider.GetRequiredService<IWalkthroughPrefsStore>());
        Assert.Equal("walkthrough:prefs-store", store.Part.Name);
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.GetAsync("p", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.SetAsync("p", new WalkthroughPrefs(false, false, "welcome", []), TestContext.Current.CancellationToken));
        Assert.Contains("database", Assert.Single(degraded.Snapshot()).Reason);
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

    private sealed class RecordingParts : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }
}

using Bazaar.Degradation;
using Bazaar.Server.TimeMachine.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.TimeMachine.Tests;

/// <summary>Composition without a database: the refusing default, and the Postgres provider replacing it. No connection is opened.</summary>
public sealed class TimeMachineRegistrationTests
{
    [Fact]
    public async Task Default_fork_link_store_refuses_and_reports_the_missing_database_when_no_postgres_provider_is_composed()
    {
        var parts = new RecordingParts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddBazaarTimeMachine();

        using var provider = services.BuildServiceProvider();

        var store = Assert.IsType<UnavailableForkLinkStore>(provider.GetRequiredService<IForkLinkStore>());
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.FindAsync(Guid.NewGuid(), 1, Guid.NewGuid(), ct));
        Assert.Empty(await store.ListBySourceAsync(Guid.NewGuid(), ct));
        Assert.Contains("database", Assert.Single(parts.Snapshot()).Reason);
        Assert.Null(provider.GetService<IReplayMarkerSource>());
    }

    [Fact]
    public void Postgres_provider_without_a_data_source_keeps_the_refusing_store()
    {
        var services = new ServiceCollection();
        services.AddBazaarTimeMachine();
        services.AddBazaarTimeMachinePostgres();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableForkLinkStore>(provider.GetRequiredService<IForkLinkStore>());
    }

    [Fact]
    public void Postgres_provider_replaces_the_fork_link_store_and_adds_the_marker_source()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=bazaar_unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddBazaarTimeMachine();
        services.AddBazaarTimeMachinePostgres();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresForkLinkStore>(provider.GetRequiredService<IForkLinkStore>());
        Assert.IsType<PostgresReplayMarkerSource>(provider.GetRequiredService<IReplayMarkerSource>());
    }

    [Fact]
    public void Postgres_provider_yields_to_a_marker_source_the_host_registered()
    {
        using var dataSource = NpgsqlDataSource.Create("Host=localhost;Database=bazaar_unused");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<IReplayMarkerSource, NoMarkers>();
        services.AddBazaarTimeMachinePostgres();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<NoMarkers>(provider.GetRequiredService<IReplayMarkerSource>());
    }

    private sealed class NoMarkers : IReplayMarkerSource
    {
        public Task<IReadOnlyList<ReplayMarker>> ListAsync(DateTimeOffset since, DateTimeOffset until, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReplayMarker>>([]);
    }

    private sealed class RecordingParts : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }
}

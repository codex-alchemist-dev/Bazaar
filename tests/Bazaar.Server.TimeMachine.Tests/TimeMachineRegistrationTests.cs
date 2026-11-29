using Bazaar.Server.TimeMachine.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.TimeMachine.Tests;

/// <summary>Composition without a database: the in-memory default, and the Postgres provider replacing it. No connection is opened.</summary>
public sealed class TimeMachineRegistrationTests
{
    [Fact]
    public void Default_fork_link_store_is_in_memory_when_no_postgres_provider_is_composed()
    {
        var services = new ServiceCollection();
        services.AddBazaarTimeMachine();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<InMemoryForkLinkStore>(provider.GetRequiredService<IForkLinkStore>());
        Assert.Null(provider.GetService<IReplayMarkerSource>());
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
}

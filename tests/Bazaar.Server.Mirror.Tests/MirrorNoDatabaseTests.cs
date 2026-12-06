using Bazaar.Degradation;
using Bazaar.Server.Mirror.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Mirror.Tests;

/// <summary>A host with no database gets a fail-closed Mirror store, never an in-memory one (owner, 2026-12-06).</summary>
public class MirrorNoDatabaseTests
{
    private sealed class Parts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Names.Add(moduleId + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_database_the_store_refuses_writes_reads_empty_and_health_names_it(bool withPostgresProvider)
    {
        var parts = new Parts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        new MirrorComponent().AddServices(services, new ConfigurationBuilder().Build());
        if (withPostgresProvider)
        {
            services.AddBazaarMirrorPostgres();
        }

        using var sp = services.BuildServiceProvider();
        var store = Assert.IsType<UnavailableMirrorStore>(sp.GetRequiredService<IMirrorStore>());
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty(await store.ListSignalsAsync(ct));
        Assert.Null(await store.GetLatestProfileAsync(ct));
        Assert.True(await store.GetPausedAsync(ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.AddSignalAsync(
            new MirrorSignal(Guid.NewGuid(), MirrorSignalKind.CardRejected, "t", MirrorDirection.Avoid, "r", 1, "p", DateTimeOffset.UnixEpoch), ct));
        Assert.Contains("mirror:store", parts.Names);
    }
}

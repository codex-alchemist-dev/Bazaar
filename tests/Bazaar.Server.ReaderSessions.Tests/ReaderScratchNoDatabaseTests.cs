using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReaderSessions.Tests;

/// <summary>A host with no database gets a fail-closed scratch store, never an in-memory one (owner, 2026-12-06).</summary>
public sealed class ReaderScratchNoDatabaseTests
{
    private sealed class Parts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Names.Add(moduleId + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }

    [Fact]
    public async Task Default_scratch_store_refuses_writes_reads_nothing_and_health_names_it()
    {
        var parts = new Parts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddBazaarReaderSessions();
        using var sp = services.BuildServiceProvider();

        var store = Assert.IsType<UnavailableReaderScratchStore>(sp.GetRequiredService<IReaderScratchStore>());
        var ct = TestContext.Current.CancellationToken;
        var session = Guid.NewGuid();

        await Assert.ThrowsAsync<PartUnavailableException>(() => store.PutAsync(session, "k", "untrusted", ct));
        Assert.Null(await store.GetAsync(session, "k", ct));
        await store.PurgeAsync(session, ct);
        Assert.Contains("reader-sessions:scratch-store", parts.Names);
    }
}

using Bazaar.Contracts.Memory;
using Bazaar.Degradation;
using Bazaar.Server.Constellation.Memory;
using Bazaar.Server.Constellation.Memory.Context;
using Bazaar.Server.Constellation.Memory.GitVault;
using Bazaar.Server.Constellation.Memory.ReadLog;
using Bazaar.Server.Vault.Access;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Constellation.Memory;

/// <summary>Without the audit module the Postgres memory registrations refuse what must be audited and keep the rest.</summary>
public sealed class MemoryDegradationTests
{
    private static readonly DegradedPart _part = new("constellation-postgres", "memory-graph-audit", ["IAuditLog"]);

    [Fact]
    public async Task Unaudited_graph_store_refuses_writes_and_rollbacks_but_reads_through()
    {
        var inner = new ReadsOnlyStore();
        var store = new AuditRequiredMemoryGraphStore(inner, _part);
        var revision = new MemoryGraphRevision("n", 1, "alpha", "agents/alpha/memory/n.md", "t", "lesson", "active", "t1", []);

        await Assert.ThrowsAsync<PartUnavailableException>(() => store.StoreRevisionAsync(revision, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.ActivateRevisionAsync("n", 1, TestContext.Current.CancellationToken));
        Assert.Empty(await store.GetActiveAsync(["n"], TestContext.Current.CancellationToken));
        Assert.Equal(1, inner.Reads);
    }

    [Fact]
    public void Without_audit_the_audited_store_resolves_to_null()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMemoryGraphStore>(new ReadsOnlyStore());
        services.AddMemoryGraphProjection();

        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<AuditingMemoryGraphStore>());
    }

    [Fact]
    public async Task Without_audit_memory_context_answers_unavailable()
    {
        var services = new ServiceCollection();
        services.AddMemoryContext();

        using var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<IMemoryContextService>();
        var outcome = await service.RetrieveAsync(
            MemoryContextCaller.Agent("alpha"),
            new MemoryContextRequest("alpha", "anything", null, 0, 0, null),
            TestContext.Current.CancellationToken);

        Assert.Null(outcome.Result);
        Assert.Equal(MemoryContextErrorCodes.Unavailable, outcome.ErrorCode);
    }

    [Fact]
    public async Task Without_audit_the_owner_read_log_refuses_and_the_reader_is_empty()
    {
        var services = new ServiceCollection();
        services.AddMemoryReadLog();

        using var provider = services.BuildServiceProvider();
        var log = provider.GetRequiredService<IMemoryReadLog>();
        await Assert.ThrowsAsync<MemoryReadLogException>(() => log.RecordAsync([], TestContext.Current.CancellationToken));
        var page = await provider.GetRequiredService<IMemoryReadLogReader>().ListAsync(new MemoryReadLogQuery(), TestContext.Current.CancellationToken);
        Assert.Empty(page.Records);
        Assert.Null(page.Next);
    }

    private sealed class ReadsOnlyStore : IMemoryGraphStore
    {
        public int Reads { get; private set; }

        public Task StoreRevisionAsync(MemoryGraphRevision revision, CancellationToken ct) => throw new InvalidOperationException("never reached");

        public Task<bool> ActivateRevisionAsync(string noteId, long version, CancellationToken ct) => throw new InvalidOperationException("never reached");

        public Task<IReadOnlyList<MemoryGraphRevision>> GetActiveAsync(IReadOnlyCollection<string> noteIds, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult<IReadOnlyList<MemoryGraphRevision>>([]);
        }

        public Task<IReadOnlyList<MemoryGraphRevision>> ListRevisionsAsync(string noteId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MemoryGraphRevision>>([]);

        public Task<IReadOnlyList<MemoryGraphRevision>> ListRevisionsByDocAsync(Guid docId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MemoryGraphRevision>>([]);
    }
}

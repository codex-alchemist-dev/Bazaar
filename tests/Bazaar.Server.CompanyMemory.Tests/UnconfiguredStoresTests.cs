namespace Bazaar.Server.CompanyMemory.Tests;

/// <summary>The stores a host gets with no Vault and no database provider hold nothing and refuse writes (doc 25).</summary>
public sealed class UnconfiguredStoresTests
{
    [Fact]
    public async Task The_decision_store_reads_nothing_and_refuses_a_write()
    {
        var store = new UnconfiguredCompanyDecisionStore();
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty(await store.ListAsync(ct));
        await Assert.ThrowsAsync<CompanyMemoryUnavailableException>(() =>
            store.CreateAsync(new RecordDecisionRequest(Guid.NewGuid(), "a", "A", "Body.", "agent-ana"), ct));
        Assert.Empty(await store.ListAsync(ct));
    }

    [Fact]
    public async Task The_page_store_reads_nothing_and_refuses_a_write()
    {
        var store = new UnconfiguredKnowledgePageStore();
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(await store.ReadAsync("a", ct));
        Assert.Empty(await store.ListAsync(ct));
        await Assert.ThrowsAsync<CompanyMemoryUnavailableException>(() =>
            store.WriteAsync(new WriteKnowledgePageRequest(Guid.NewGuid(), "a", "A", "Body.", "agent-ana", null), ct));
    }

    [Fact]
    public async Task The_link_index_finds_no_edges_and_refuses_a_refresh()
    {
        var index = new UnconfiguredDecisionLinkIndex();
        var ct = TestContext.Current.CancellationToken;

        Assert.Empty(await index.LinksTouchingAsync("decisions/0001-a.md", ct));
        await Assert.ThrowsAsync<CompanyMemoryUnavailableException>(() => index.ReplaceAllAsync([], ct));
    }

    [Fact]
    public async Task A_refused_decision_raises_the_exception_the_route_maps_to_503()
    {
        // Covered through the service: the route maps CompanyMemoryUnavailableException to 503 (see CompanyMemoryRoutes).
        var service = new CompanyMemoryService(new UnconfiguredCompanyDecisionStore(), new UnconfiguredDecisionLinkIndex());

        var failure = await Assert.ThrowsAsync<CompanyMemoryUnavailableException>(() =>
            service.RecordDecisionAsync(new RecordDecisionRequest(Guid.NewGuid(), "a", "A", "Body.", "agent-ana"), TestContext.Current.CancellationToken));
        Assert.IsAssignableFrom<InvalidOperationException>(failure);
    }
}

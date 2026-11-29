using Bazaar.Server.Providers;

namespace Bazaar.Search.Tests;

/// <summary>The neutral Search module's provider choice: the first usable provider answers, and none usable means unavailable.</summary>
public sealed class SearchServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A provider that records what it was asked and reports its own usability.</summary>
    private sealed class StubProvider : ISearchProvider
    {
        private readonly bool _usable;

        public StubProvider(string kind, bool usable)
        {
            Kind = kind;
            _usable = usable;
        }

        public List<string> Indexed { get; } = [];

        public string Kind { get; }

        public ProviderStatus Probe() => new(Kind, _usable, [], _usable ? null : "stub unavailable");

        public Task IndexAsync(SearchDocument doc, CancellationToken ct)
        {
            Indexed.Add(doc.Id);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SearchHit>> QueryAsync(SearchQuery query, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SearchHit>>([new(Kind, 1.0)]);
    }

    [Fact]
    public async Task The_first_usable_provider_answers_in_registration_order()
    {
        var down = new StubProvider("down", usable: false);
        var first = new StubProvider("first", usable: true);
        var second = new StubProvider("second", usable: true);
        var service = new SearchService([down, first, second]);

        var hits = await service.QueryAsync(new SearchQuery("s", "text", 5), Ct);

        Assert.True(service.Available);
        Assert.Equal(["first"], hits.Select(h => h.Id));
        Assert.Empty(second.Indexed);
    }

    [Fact]
    public async Task Indexing_goes_to_the_first_usable_provider()
    {
        var provider = new StubProvider("only", usable: true);
        var service = new SearchService([provider]);

        await service.IndexAsync(new SearchDocument("doc-1", "s", "body"), Ct);

        Assert.Equal(["doc-1"], provider.Indexed);
    }

    [Fact]
    public async Task With_no_usable_provider_the_service_is_unavailable_and_returns_nothing()
    {
        var service = new SearchService([new StubProvider("down", usable: false)]);

        var hits = await service.QueryAsync(new SearchQuery("s", "text", 5), Ct);

        Assert.False(service.Available);
        Assert.Empty(hits);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.IndexAsync(new SearchDocument("d", "s", "t"), Ct));
    }

    [Fact]
    public void With_no_providers_registered_the_service_is_unavailable()
    {
        Assert.False(new SearchService([]).Available);
    }
}

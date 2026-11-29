namespace Bazaar.Search;

/// <summary>
/// The Search module's one decision about providers: it uses the first registered provider that reports itself usable, in
/// registration order. With none usable, <see cref="Available"/> is false and queries return nothing.
/// </summary>
public sealed class SearchService(IEnumerable<ISearchProvider> providers) : ISearchService
{
    private readonly ISearchProvider[] _providers = providers.ToArray();

    /// <inheritdoc />
    public bool Available => Usable() is not null;

    /// <inheritdoc />
    public Task IndexAsync(SearchDocument doc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var provider = Usable() ?? throw new InvalidOperationException("No search provider is usable.");
        return provider.IndexAsync(doc, ct);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SearchHit>> QueryAsync(SearchQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var provider = Usable();
        return provider is null
            ? Task.FromResult<IReadOnlyList<SearchHit>>([])
            : provider.QueryAsync(query, ct);
    }

    private ISearchProvider? Usable() => _providers.FirstOrDefault(p => p.Probe().Usable);
}

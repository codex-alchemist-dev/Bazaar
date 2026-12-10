namespace Bazaar.Server.RepoMap;

/// <summary>The default <see cref="IRepoToolFactory"/>: ripgrep search and the symbol-extractor repo map, each over the given workspace.</summary>
public sealed class RepoToolFactory(IEnumerable<ISymbolExtractor> extractors, ITokenCounter tokens) : IRepoToolFactory
{
    private readonly ISymbolExtractor[] _extractors = [.. extractors ?? throw new ArgumentNullException(nameof(extractors))];
    private readonly ITokenCounter _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));

    /// <inheritdoc />
    public ISearchTool CreateSearch(IRepoWorkspace workspace) => new RipgrepSearchTool(workspace);

    /// <inheritdoc />
    public IRepoMapBuilder CreateRepoMap(IRepoWorkspace workspace) => new RepoMapBuilder(workspace, _extractors, _tokens);
}

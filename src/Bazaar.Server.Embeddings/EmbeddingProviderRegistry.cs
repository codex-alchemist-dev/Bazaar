using Microsoft.Extensions.Options;

namespace Bazaar.Server.Embeddings;

/// <summary>
/// Builds the configured providers once and serves them by id. Each kind is built by the provider module that registered an
/// <see cref="IEmbeddingProviderFactory"/> for it. A configured kind with no installed factory, or a bad entry, fails at construction,
/// so startup shows it.
/// </summary>
public sealed class EmbeddingProviderRegistry : IEmbeddingProviderRegistry, IDisposable
{
    private readonly Dictionary<string, IEmbeddingProvider> _providers = new(StringComparer.Ordinal);

    public EmbeddingProviderRegistry(IOptions<EmbeddingOptions> options, IEnumerable<IEmbeddingProviderFactory> factories)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(factories);

        var byKind = new Dictionary<EmbeddingProviderKind, IEmbeddingProviderFactory>();
        foreach (var factory in factories)
        {
            if (!byKind.TryAdd(factory.Kind, factory))
            {
                throw new InvalidOperationException($"Two embedding provider modules claim the kind {factory.Kind}.");
            }
        }

        foreach (var entry in options.Value.Providers)
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                throw new InvalidOperationException("An embedding provider needs an Id.");
            }

            if (_providers.ContainsKey(entry.Id))
            {
                throw new InvalidOperationException($"Embedding provider id '{entry.Id}' is configured twice.");
            }

            if (!byKind.TryGetValue(entry.Kind, out var factory))
            {
                throw new InvalidOperationException(
                    $"Embedding provider '{entry.Id}' uses the kind {entry.Kind}, but no provider module for it is installed.");
            }

            _providers[entry.Id] = factory.Create(entry);
        }
    }

    public IReadOnlyCollection<string> ProviderIds => _providers.Keys;

    public bool TryGet(string providerId, out IEmbeddingProvider provider)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        return _providers.TryGetValue(providerId, out provider!);
    }

    public void Dispose()
    {
        foreach (var provider in _providers.Values)
        {
            if (provider is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}

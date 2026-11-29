namespace Bazaar.Server.Embeddings;

/// <summary>
/// Builds <see cref="FakeEmbeddingProvider"/>. For tests and development only: the host does not compose this module, so a
/// production configuration that names the Fake kind fails at startup (round 40).
/// </summary>
public sealed class FakeEmbeddingProviderFactory : IEmbeddingProviderFactory
{
    /// <inheritdoc />
    public EmbeddingProviderKind Kind => EmbeddingProviderKind.Fake;

    /// <inheritdoc />
    public IEmbeddingProvider Create(EmbeddingProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new FakeEmbeddingProvider(
            options.Dimensions,
            string.IsNullOrWhiteSpace(options.ModelId) ? FakeEmbeddingProvider.DefaultModelId : options.ModelId);
    }
}

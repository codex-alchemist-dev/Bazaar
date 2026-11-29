namespace Bazaar.Server.Embeddings;

/// <summary>
/// Builds <see cref="GatewayEmbeddingProvider"/>. It needs an <see cref="IGatewayEmbeddingClient"/>, which the gateway does not provide
/// yet, so until then a configured Gateway entry fails at startup with a clear message.
/// </summary>
public sealed class GatewayEmbeddingProviderFactory(IGatewayEmbeddingClient? client = null) : IEmbeddingProviderFactory
{
    /// <inheritdoc />
    public EmbeddingProviderKind Kind => EmbeddingProviderKind.Gateway;

    /// <inheritdoc />
    public IEmbeddingProvider Create(EmbeddingProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new GatewayEmbeddingProvider(
            client ?? throw new InvalidOperationException(
                $"Embedding provider '{options.Id}' uses the gateway, which has no embeddings call yet (blocked on the Gateway work)."),
            options);
    }
}

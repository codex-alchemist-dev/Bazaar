using Bazaar.Resilience;
using Bazaar.Server.Secrets;

namespace Bazaar.Server.Embeddings;

/// <summary>
/// Builds <see cref="OpenAiCompatibleEmbeddingProvider"/> with its own <see cref="HttpClient"/>, timed out as the entry says. The
/// provider owns that client and disposes it with the registry.
/// </summary>
public sealed class OpenAiCompatibleEmbeddingProviderFactory(ISecretResolver? secrets = null) : IEmbeddingProviderFactory
{
    /// <inheritdoc />
    public EmbeddingProviderKind Kind => EmbeddingProviderKind.OpenAiCompatible;

    /// <inheritdoc />
    public IEmbeddingProvider Create(EmbeddingProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));
        var http = ResilientHttpClient.Create(
            "embeddings-remote",
            new HttpResilienceProfile { TotalTimeout = timeout, AttemptTimeout = timeout, IdleTimeout = timeout, MaxRetries = 2, MaxConcurrency = 16 });
        try
        {
            return new OpenAiCompatibleEmbeddingProvider(http, options, secrets);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }
}

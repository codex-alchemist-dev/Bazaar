namespace Bazaar.Server.Embeddings;

/// <summary>
/// Builds the providers of one <see cref="EmbeddingProviderKind"/> (round 40). Each provider module registers one factory and the host
/// composes the modules it ships. The neutral <c>Bazaar.Server.Embeddings</c> project only asks the factory whose kind matches a
/// configured entry, so it never references a provider.
/// </summary>
public interface IEmbeddingProviderFactory
{
    /// <summary>The kind this factory builds.</summary>
    EmbeddingProviderKind Kind { get; }

    /// <summary>Builds one provider from its configuration entry. Throws on a configuration it cannot use, so startup shows it.</summary>
    IEmbeddingProvider Create(EmbeddingProviderOptions options);
}

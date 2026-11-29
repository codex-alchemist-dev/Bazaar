using Bazaar.Server.Embeddings.Indexing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Embeddings.Postgres;

/// <summary>Registers the Postgres stores for the Embeddings component.</summary>
public static class EmbeddingsPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="PostgresEmbeddingProfileStore"/> as <see cref="IEmbeddingProfileStore"/> and <see cref="PostgresEmbeddingIndexStore"/>
    /// as <see cref="IEmbeddingIndexStore"/> (TryAdd). The component's indexer needs them, so the host calls this next to the component.
    /// Needs an <c>NpgsqlDataSource</c> in the container.
    /// </summary>
    public static IServiceCollection AddBazaarEmbeddingsPostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IEmbeddingProfileStore, PostgresEmbeddingProfileStore>();
        services.TryAddSingleton<IEmbeddingIndexStore, PostgresEmbeddingIndexStore>();
        return services;
    }
}

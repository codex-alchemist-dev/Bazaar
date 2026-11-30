using Cdax.Settings;

namespace Bazaar.Server.Embeddings;

/// <summary>
/// Reads <c>memory.embedding_profile</c> from the settings store. The host registers it, because the store is an <see cref="ISettingStore"/>
/// from <c>Cdax.Settings</c> that the host hands in.
/// </summary>
public sealed class SettingStoreEmbeddingSettingSource(ISettingStore store) : IEmbeddingSettingSource
{
    public Task<string> GetEmbeddingProfileSettingAsync(CancellationToken cancellationToken) =>
        store.GetAsync(EmbeddingSettings.EmbeddingProfileKey, cancellationToken: cancellationToken);
}

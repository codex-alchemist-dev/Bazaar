using Bazaar.Server.Gateway.Data;

namespace Bazaar.Server.Gateway.Catalogue;

/// <summary>
/// The provider and model rows the refresher reads and writes. A storage provider registers the implementation
/// (the Postgres one is <c>Bazaar.Server.Gateway.Catalogue.Postgres</c>).
/// </summary>
public interface ICatalogueStore
{
    Task<IReadOnlyList<GwProvider>> ListProvidersAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<GwModel>> ListModelsAsync(string providerId, CancellationToken cancellationToken);

    Task UpsertModelAsync(GwModel model, CancellationToken cancellationToken);
}

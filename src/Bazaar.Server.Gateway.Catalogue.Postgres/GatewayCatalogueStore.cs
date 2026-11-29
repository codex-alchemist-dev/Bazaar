using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Postgres;

namespace Bazaar.Server.Gateway.Catalogue.Postgres;

/// <summary>The catalogue store over <see cref="GatewayDirectoryRepository"/> (Npgsql).</summary>
public sealed class GatewayCatalogueStore(GatewayDirectoryRepository repository) : ICatalogueStore
{
    public Task<IReadOnlyList<GwProvider>> ListProvidersAsync(CancellationToken cancellationToken) => repository.ListProvidersAsync(cancellationToken);

    public Task<IReadOnlyList<GwModel>> ListModelsAsync(string providerId, CancellationToken cancellationToken) => repository.ListModelsAsync(providerId, cancellationToken);

    public Task UpsertModelAsync(GwModel model, CancellationToken cancellationToken) => repository.UpsertModelAsync(model, cancellationToken);
}

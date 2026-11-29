using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.Catalogue.Postgres;

/// <summary>Registers the Postgres catalogue store. The catalogue refresher needs an <see cref="ICatalogueStore"/> from a provider such as this one.</summary>
public static class CatalogueStorePostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="GatewayCatalogueStore"/> as <see cref="ICatalogueStore"/> (TryAdd). Needs <see cref="GatewayDirectoryRepository"/> in the container (<c>AddBazaarGateway</c>).</summary>
    public static IServiceCollection AddBazaarCatalogueStorePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICatalogueStore>(sp => new GatewayCatalogueStore(sp.GetRequiredService<GatewayDirectoryRepository>()));
        return services;
    }
}

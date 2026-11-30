using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Gateway.Catalogue.Postgres;

/// <summary>Registers the Postgres catalogue store and the dated price table store (doc 23). The catalogue refresher needs an <see cref="ICatalogueStore"/> from a provider such as this one.</summary>
public static class CatalogueStorePostgresServiceCollectionExtensions
{
    /// <summary>Registers <see cref="GatewayCatalogueStore"/> as <see cref="ICatalogueStore"/> (TryAdd). Needs <see cref="GatewayDirectoryRepository"/> in the container (<c>AddBazaarGateway</c>).</summary>
    public static IServiceCollection AddBazaarCatalogueStorePostgres(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ICatalogueStore>(sp => new GatewayCatalogueStore(sp.GetRequiredService<GatewayDirectoryRepository>()));
        services.TryAddSingleton<IPriceTableStore>(sp => new PostgresPriceTableStore(sp.GetRequiredService<NpgsqlDataSource>()));
        return services;
    }
}

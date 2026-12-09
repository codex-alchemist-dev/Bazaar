using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.WebAdmin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gateway.Catalogue;

/// <summary>
/// Gateway catalogue refresh as a Bazaar Component (docs/design/05-model-gateway.md, work package 11). Needs the gateway's
/// repositories (<c>AddBazaarGateway</c>), an <see cref="ICatalogueSchedule"/> and the shared <c>HttpClient</c> that <c>AddBazaarGateway</c> registers.
/// </summary>
public sealed class CatalogueComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gateway-catalogue",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["settings"],
        SoftDependsOn: ["gateway"],
        Provides: ["gateway:catalogue"],
        Description: "Refreshes the model gateway catalogue from provider sources on a schedule.",
        Tags: ["ai-gateway", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.AddBazaarCatalogue();
        // usage.price_stale_days (doc 23): an invalid Bazaar:Gateway:PriceTable:StaleDays fails the start, not the first cost read.
        var staleDays = PriceStaleDays.Parse(configuration?[PriceStaleDays.ConfigKey]);
        services.AddSingleton<ISettingContribution, CatalogueSettingContribution>();
        // The live value: a change of usage.price_stale_days at run time reaches the cost calculators within the refresh interval.
        services.TryAddSingleton<IPriceStaleDaysSource>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingsPriceStaleDays(store, staleDays, sp.GetService<TimeProvider>())
            : new FixedPriceStaleDays(staleDays));
        // The dated price table (doc 23). The gateway and the Observatory both take it from here.
        services.TryAddSingleton(sp => PriceTables.Resolve(sp.GetService<IConfiguration>(), sp.GetService<IPriceTableStore>()));
    }
}

/// <summary>DI registration for the catalogue refresher and its scheduled service.</summary>
public static class CatalogueServiceCollectionExtensions
{
    public static IServiceCollection AddBazaarCatalogue(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IProviderModelLister>(sp => new HttpProviderModelLister(
            sp.GetRequiredService<ICatalogueStore>(),
            sp.GetRequiredService<Pipeline.IProviderSecretSource>(),
            sp.GetRequiredService<HttpClient>(),
            sp.GetServices<IModelListProtocol>()));
        services.TryAddSingleton<CatalogueLastRun>();
        services.TryAddSingleton<ICatalogueRefresher>(sp => new RecordingCatalogueRefresher(
            new CatalogueRefresher(
                sp.GetRequiredService<ICatalogueStore>(),
                sp.GetRequiredService<IProviderModelLister>(),
                sp.GetService<TimeProvider>()),
            sp.GetRequiredService<CatalogueLastRun>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IAdminCatalogueRefresh>(sp => new CatalogueAdminPort(
            sp.GetRequiredService<ICatalogueRefresher>(),
            sp.GetRequiredService<CatalogueLastRun>(),
            sp.GetService<TimeProvider>()));
        services.AddHostedService<CatalogueRefreshService>();
        return services;
    }
}

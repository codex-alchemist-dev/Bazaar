using Bazaar.Server.BrowserPool.Abstractions;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Settings;

/// <summary>The settings-composition feature component. It registers the settings-backed browser placement source (doc 59 section 7).</summary>
public sealed class SettingsCompositionComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "settings-composition",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["settings:composition"],
        Description: "Settings composition feature that supplies the settings-backed browser placement source.",
        Tags: ["settings", "browser"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // The pool reads browser.placement.anonymous through this port. Replace any earlier registration (the pool's fixed default);
        // the pool only adds its default when none exists, so load order does not matter. Without a store the default stays pool_vm.
        services.RemoveAll<IBrowserPlacementSource>();
        services.AddSingleton<IBrowserPlacementSource>(sp => sp.GetService<ISettingStore>() is { } store
            ? new SettingStoreBrowserPlacementSource(store)
            : new FixedBrowserPlacementSource(BrowserPlacement.PoolVm));
    }
}

using Bazaar.Server.Modules.Health;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Reimport.SettingsTarget;

/// <summary>
/// The settings re-import target as a provider module (doc 76 sections 6.1 and 6.4): it adds <see cref="SettingTarget"/> to the set of
/// <see cref="IReimportTarget"/>s the Reimport service writes through. It reads and writes only through the settings registry and store
/// the Settings module registers.
/// </summary>
public sealed class ReimportSettingsTargetComponent : ICdaxModule
{
    /// <summary>The manifest. Optional and off by default.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "reimport-settings-target",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["reimport", "settings"],
        Provides: ["reimport-target:setting"],
        EnabledByDefault: false,
        Description: "Re-imports install settings through the settings store, with its floors, roles and approval rules intact.",
        Tags: ["reimport", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<SettingRegistry>(),
            ModuleProbe.Resolves<ISettingStore>(),
            ModuleProbe.Resolves<IInstallSettingValues>());
        services.TryAddSingleton<IReimportSettingRoles, FailClosedSettingRoles>();
        services.AddSingleton<IReimportTarget>(sp => new SettingTarget(
            sp.GetRequiredService<SettingRegistry>(),
            sp.GetRequiredService<IInstallSettingValues>(),
            sp.GetRequiredService<ISettingStore>(),
            sp.GetRequiredService<IReimportSettingRoles>()));
    }
}

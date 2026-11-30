using Cdax.Kodo.Modules;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.InstalledModules;

/// <summary>
/// Owner-managed install set (docs/design/BAZAAR-COMPONENTS.md section 3, PROPOSED). Registers the service over the file store. The host adds
/// the file to configuration with <see cref="InstalledModulesConfiguration.AddInstalledModules"/> before the service graph is built.
/// </summary>
public sealed class InstalledModulesComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "installed-modules",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:installed-modules"],
        SoftDependsOn: ["install"],
        Description: "The owner's install set: which shipped modules are on. Uninstall turns a module off and keeps its data.",
        Tags: ["platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IModuleHealth>(sp => new InstalledModulesHealth(ManifestDefinition, sp.GetRequiredService<IInstalledModulesStore>()));
        services.AddSingleton<IInstalledModulesStore>(new InstalledModulesFile(InstalledModulesFile.Locate(configuration)));
        services.AddSingleton<IInstalledModules>(sp => new InstalledModulesService(
            sp.GetService<ShippedModules>()?.Manifests ?? [],
            sp.GetRequiredService<IInstalledModulesStore>(),
            sp.GetService<IInstalledModulesAudit>(),
            clock: null,
            gates: sp.GetServices<IInstalledModulesGate>()));
    }
}

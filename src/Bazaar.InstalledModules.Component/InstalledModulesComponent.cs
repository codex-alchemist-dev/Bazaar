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
public sealed class InstalledModulesComponent : ICdaxModule, Bazaar.Host.Bootstrap.IHostBootstrap
{
    /// <summary>
    /// The host bootstrap port (BAZAAR-COMPONENTS section 3.1, PROPOSED): adds the owner's install set as <c>Cdax:Modules:&lt;id&gt;:Enabled</c>
    /// configuration before the service graph is built, and registers the shipped manifests the install service reads. No database needed.
    /// </summary>
    public void Bootstrap(Bazaar.Host.Bootstrap.HostBootstrapContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ((IConfigurationBuilder)context.Configuration).AddInstalledModules(new InstalledModulesFile(InstalledModulesFile.Locate(context.Configuration)));
        ShippedModules.AddShippedModules(context.Services, context.Manifests);
    }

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

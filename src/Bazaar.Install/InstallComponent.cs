using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Install;

/// <summary>
/// The module install feature as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md section 2). Its manifest is declared here so
/// the kernel sees the module. Its services are still registered by the host through the install extensions, so this component
/// registers nothing yet.
/// </summary>
public sealed class InstallComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "install",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:install"],
        Description: "Module install gate. Checks each module's signature, host and permissions before the module is allowed to load.",
        Tags: ["platform", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // The install-set module (BAZAAR-COMPONENTS section 3) audits its changes through the install gate's store when one is registered.
        services.TryAddSingleton<Bazaar.InstalledModules.IInstalledModulesAudit>(sp =>
            sp.GetService<Bazaar.Install.Abstractions.IModuleInstallStore>() is { } store ? new InstallStoreAudit(store) : NoAudit.Instance);
        // Behaviour neutral otherwise: no other registrations move into the component in this change.
    }
}

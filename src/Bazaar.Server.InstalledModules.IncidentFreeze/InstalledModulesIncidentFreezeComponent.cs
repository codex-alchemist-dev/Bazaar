using Bazaar.InstalledModules;
using Bazaar.Server.Kodo.Incidents;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.InstalledModules.IncidentFreeze;

/// <summary>
/// Plugs module installs into Kodo incident mode (doc 46 section 16.3): registers <see cref="InstalledModulesIncidentFreeze"/> as a freeze
/// listener and as the install service's gate. Without the incident module nothing calls the listener and the gate always allows.
/// </summary>
public sealed class InstalledModulesIncidentFreezeComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "installed-modules-incident-freeze",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["kodo:freeze:installed-modules"],
        Description: "Blocks module installs and uninstalls while a Kodo incident is open.",
        Tags: ["observability", "safety", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Resolves<InstalledModulesIncidentFreeze>("freeze"));

        // Added once: a second call leaves the first registration.
        if (services.Any(d => d.ServiceType == typeof(InstalledModulesIncidentFreeze)))
        {
            return;
        }

        services.AddSingleton<InstalledModulesIncidentFreeze>();
        services.AddSingleton<IKodoFreezeListener>(sp => sp.GetRequiredService<InstalledModulesIncidentFreeze>());
        services.AddSingleton<IInstalledModulesGate>(sp => sp.GetRequiredService<InstalledModulesIncidentFreeze>());
    }
}

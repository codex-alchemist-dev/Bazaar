using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions;

/// <summary>
/// The module permission feature as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md section 2). Its manifest is declared here
/// so the kernel sees the module. Its services are still registered by the host through the module permission extensions, so this
/// component registers nothing yet.
/// </summary>
public sealed class ModulePermissionsComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:module-permissions"],
        Description: "Module permissions. Decides and records which permissions each installed module is granted.",
        Tags: ["security", "platform"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // Behaviour neutral: no registrations move into the component in this change.
    }
}

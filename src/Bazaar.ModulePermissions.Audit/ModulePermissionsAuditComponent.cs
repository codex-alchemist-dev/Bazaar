using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.ModulePermissions.Audit;

/// <summary>
/// The module permission audit feature as a Bazaar Component (docs/design/BAZAAR-COMPONENTS.md section 2). Its manifest is declared
/// here so the kernel sees the module. Its services are still registered by the host through the audit extensions, so this
/// component registers nothing yet.
/// </summary>
public sealed class ModulePermissionsAuditComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-permissions-audit",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:module-permissions-audit"],
        Description: "Audit feature for module permissions. Records permission changes and decisions to the audit trail.",
        Tags: ["audit", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        // Behaviour neutral: no registrations move into the component in this change.
    }
}

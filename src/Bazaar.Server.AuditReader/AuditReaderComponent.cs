using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditReader;

/// <summary>Read-only audit port for the web admin panel (docs/design/51-web-admin-module.md section 5). No SQL migrations of its own.</summary>
public sealed class AuditReaderComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-reader",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        Provides: ["feature:audit-reader"],
        Description: "Read-only audit log port for the admin web panel. Returns newest-first entries with kinds and labels, never payloads.",
        Tags: ["audit", "observability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddBazaarAuditReader();
    }
}

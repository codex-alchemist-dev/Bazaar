using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditView;

/// <summary>
/// The scoped audit viewer (doc 48 section 5.4, doc 40) as a Bazaar Component. It needs <c>IAuditLog</c> (to record each view as an
/// <c>audit.view</c> row) and <c>IPermissionChecker</c> (the roles component) for the scope. Its read port <c>IAuditViewSource</c> is
/// registered by the <c>audit-view-postgres</c> provider, so without that provider the viewer resolves no source and shows nothing.
/// </summary>
public sealed class AuditViewComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-view",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit", "roles"],
        Provides: ["feature:audit-view"],
        Description: "Scoped audit viewer: lists audit_log rows for people with the audit scope.",
        Tags: ["audit", "security"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarAuditView();
        services.AddModuleHealth(Manifest);
    }
}

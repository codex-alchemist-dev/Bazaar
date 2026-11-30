using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditView.Postgres;

/// <summary>
/// The manifest of the Postgres read port of the audit viewer (doc 40 "No Postgres adapter yet"; doc 48 section 5.4). Doc 40 expects the
/// host to adapt <c>audit_log</c> to <c>IAuditViewSource</c>; <c>AddBazaarAuditViewPostgres</c> does that in this provider project, so the
/// host holds no Npgsql (its Npgsql baseline is shrink-only). Like the other Postgres provider manifests, <see cref="AddServices"/>
/// registers nothing: the host calls <c>AddBazaarAuditViewPostgres</c> (HostApplicationExtensions) beside the audit reader's store.
/// </summary>
public sealed class AuditViewPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-view-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit", "audit-view"],
        Provides: ["audit-view:provider:postgres"],
        Description: "Postgres read port that serves audit_log rows to the audit viewer.",
        Tags: ["audit", "storage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>The host composes <c>AddBazaarAuditViewPostgres</c> (see the class summary); this adds only the health contract.</summary>
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

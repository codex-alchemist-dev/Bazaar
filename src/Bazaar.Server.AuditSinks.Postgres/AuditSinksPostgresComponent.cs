using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.AuditSinks.Postgres;

/// <summary>
/// The manifest of the Postgres adapters of the audit sinks (doc 40, doc 48 section 5.4): the cursor store and the chain reader that a
/// dispatcher needs. Its id is <c>auditsinks</c> because doc 40 names the migration namespace <c>auditsinks</c> (the folder
/// <c>Sql/components/auditsinks</c>), and the migration runner takes that namespace from this id. Like the other Postgres provider
/// manifests, <see cref="AddServices"/> registers nothing: the host composes the store with <c>AddBazaarAuditSinksPostgres</c>
/// (HostApplicationExtensions), so the host's durable-store check sees the call. It holds no sink, so no sink runs.
/// </summary>
public sealed class AuditSinksPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "auditsinks",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["audit", "audit-sinks"],
        Provides: ["audit-sinks:provider:postgres"],
        Description: "Postgres cursor store and chain reader for the audit sinks.",
        Tags: ["audit", "storage"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>The host composes <c>AddBazaarAuditSinksPostgres</c> (see the class summary); this adds only the health contract.</summary>
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

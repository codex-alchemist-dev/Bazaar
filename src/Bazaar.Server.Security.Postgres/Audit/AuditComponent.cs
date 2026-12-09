using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Security.Audit.Anchors;
using Bazaar.Server.Security.Audit.Db;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.Security.Audit.Components;

/// <summary>
/// The Postgres audit log (doc 15) as a Bazaar Component. Registers <see cref="IAuditLog"/> on the shared
/// <see cref="NpgsqlDataSource"/>. It depends on no other component; the database provider component (<c>Bazaar.Host.Database.Postgres</c>) provides the data source.
/// </summary>
public sealed class AuditComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:audit"],
        Description: "Postgres audit log: the append-only record of security-relevant actions that every module writes to.",
        Tags: ["audit", "data"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest,
            ModuleProbe.Resolves<IAuditLog>("audit-log"),
            ModuleProbe.Resolves<ITransactionalAuditLog>("transactional-audit-log"));
        // One instance serves both ports. It is built over the shared data source, which the database provider component supplies.
        services.TryAddSingleton(typeof(PostgresAuditLog), sp => new PostgresAuditLog(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IAuditLog>(sp => sp.GetRequiredService<PostgresAuditLog>());
        services.TryAddSingleton<ITransactionalAuditLog>(sp => sp.GetRequiredService<PostgresAuditLog>());
        services.TryAddSingleton<IAuditLogLookup>(sp => sp.GetRequiredService<PostgresAuditLog>());
        // Anchoring is off by default: this registers nothing unless the AuditAnchor section enables it, and throws at startup when it
        // is enabled without a valid target.
        services.AddAuditAnchoring(configuration);
        services.AddAuditAnchoringPostgres(configuration);
    }
}

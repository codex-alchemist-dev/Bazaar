using Bazaar.Server.Host.Startup;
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

namespace Bazaar.Server.Host.Components.Audit;

/// <summary>
/// The Postgres audit log (doc 15) as a Bazaar Component. Registers <see cref="IAuditLog"/> on the shared
/// <see cref="NpgsqlDataSource"/>. It depends on no other component; the kernel's <c>DatabaseConnection</c> provides the data source.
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
        services.TryAddSingleton(sp => SharedDataSource(sp));
        services.TryAddSingleton<PostgresAuditLog>();
        services.TryAddSingleton<IAuditLog>(sp => sp.GetRequiredService<PostgresAuditLog>());
        services.TryAddSingleton<ITransactionalAuditLog>(sp => sp.GetRequiredService<PostgresAuditLog>());
        services.TryAddSingleton<IAuditLogLookup>(sp => sp.GetRequiredService<PostgresAuditLog>());
        // Anchoring is off by default: this registers nothing unless the AuditAnchor section enables it, and throws at startup when it
        // is enabled without a valid target.
        services.AddAuditAnchoring(configuration);
        services.AddAuditAnchoringPostgres(configuration);
    }

    /// <summary>
    /// The one <see cref="NpgsqlDataSource"/>. <see cref="DatabaseConnection"/> resolves the secret once and caches the source,
    /// so this returns that same instance. The resolve is synchronous because the factory is; it runs once, at first use.
    /// </summary>
    private static NpgsqlDataSource SharedDataSource(IServiceProvider sp) =>
        sp.GetRequiredService<DatabaseConnection>().GetAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
}

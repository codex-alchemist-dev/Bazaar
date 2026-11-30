using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ReadAudit.Npgsql;

/// <summary>
/// The Npgsql provider for read audit as a Bazaar Component. A provider implements a neutral contract and owns no abstractions
/// project of its own, so this class only declares its manifest. The registrations stay in
/// <see cref="ReadAuditNpgsqlServiceCollectionExtensions"/>; nothing is registered here yet.
/// </summary>
public sealed class ReadAuditNpgsqlComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "read-audit-npgsql",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // The audited data source wraps the read-audit auditor, so this provider needs read-audit.
        DependsOn: ["read-audit"],
        Provides: ["read-audit:data-source:npgsql"],
        Description: "Npgsql provider for read audit that records reads of Postgres data into the audit trail.",
        Tags: ["audit", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

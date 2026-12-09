using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Audit.Compliance.Postgres;

/// <summary>
/// Provides <see cref="Bazaar.Server.Compliance.IAuditSummarySource"/> from the audit chain (doc 48 sections 5 and 12). It needs the shared
/// <c>NpgsqlDataSource</c> from the host; the audit tables are created by the host's own migrations. The verify bound is read from
/// <c>Bazaar:Compliance:AuditSummary:MaxVerifyRows</c>.
/// </summary>
public sealed class AuditComplianceComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "audit-compliance",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance"],
        Provides: ["provider:audit-compliance"],
        Description: "Audit chain summary (counts and a verification verdict) for compliance reports.",
        Tags: ["audit", "compliance", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        var defaults = new AuditSummaryOptions();
        var max = long.TryParse(configuration["Bazaar:Compliance:AuditSummary:MaxVerifyRows"], out var parsed) && parsed > 0 ? parsed : defaults.MaxVerifyRows;
        services.TryAddSingleton(new AuditSummaryOptions(max));
        services.TryAddSingleton<Bazaar.Server.Compliance.IAuditSummarySource, PostgresAuditSummarySource>();
    }
}

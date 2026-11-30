using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.ExportFramework.Postgres;

/// <summary>
/// The Postgres provider of the export framework (docs/design/76-reimport-and-export-framework.md section 5.4): it keeps run records in
/// <c>export_run</c>. It depends on <c>export-framework</c>, so it is composed after it and replaces the process-local run store.
/// Needs the shared <c>NpgsqlDataSource</c> the host registers, and the <c>export_framework</c> migration of the framework module.
/// </summary>
public sealed class ExportFrameworkPostgresComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "export-framework-postgres",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["export-framework"],
        Provides: ["export-framework:run-store:postgres"],
        EnabledByDefault: false,
        Description: "Postgres provider for the export framework: durable export run records in the export_run table.",
        Tags: ["export", "data", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddBazaarExportFrameworkPostgres();
    }
}

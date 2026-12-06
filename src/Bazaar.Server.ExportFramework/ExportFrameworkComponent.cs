using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// The export framework (docs/design/76-reimport-and-export-framework.md section 5) as a Bazaar Component. It holds the registry that
/// provider modules (<c>Bazaar.Server.Export.*</c>) register into; it never names a format. Optional: off by default, like every
/// module. The Postgres <c>export_run</c> store is a later provider; the process-local store and the directory file store ship here.
/// </summary>
public sealed class ExportFrameworkComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "export_framework";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "export-framework",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        SoftDependsOn: ["portability", "reimport", "narrative", "kodo", "degradation"],
        Provides: ["feature:export-framework"],
        EnabledByDefault: false,
        // Identity (export key), the access policy and the data source are used when present; without them signing and every export fail closed.
        Description: "Export framework: a registry of export providers with scope checks, outbound archive-bomb checks, run records and audit.",
        Tags: ["export", "portability"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<ISettingContribution, ExportFrameworkSettingContribution>();

        var options = ExportFrameworkOptions.FromConfiguration(configuration);
        services.TryAddSingleton(options);
        // No database, no run records: the stand-in refuses a run before the provider is called, and health names the missing database
        // until the Postgres provider replaces it (owner, 2026-12-06). ProcessExportRunStore is a test fake only.
        services.TryAddSingleton<IExportRunStore>(sp => new UnavailableExportRunStore(
            DatabaseDegradation.Report(sp, ManifestDefinition.Id, "run-store", "Export Framework Postgres")));
        services.TryAddSingleton<IExportFileStore>(_ => new DirectoryExportFileStore(StorageRoot(options)));
        services.TryAddSingleton(sp => new ExportRegistry(
            sp.GetServices<IExportProvider>(),
            sp.GetRequiredService<IExportRunStore>(),
            sp.GetRequiredService<IExportFileStore>(),
            sp.GetRequiredService<IAuditLog>(),
            sp.GetService<IExportAccessPolicy>(),
            sp.GetService<ISnapshotSigner>(),
            sp.GetService<IExportDataSource>(),
            sp.GetRequiredService<ExportFrameworkOptions>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IExportRegistry>(sp => sp.GetRequiredService<ExportRegistry>());
        services.AddSingleton<IModuleHealth>(sp => new ExportFrameworkHealth(Manifest, sp.GetRequiredService<ExportRegistry>(), sp.GetRequiredService<IExportFileStore>()));
    }

    private static string StorageRoot(ExportFrameworkOptions options) =>
        options.StoragePath.Length > 0 ? options.StoragePath : Path.Combine(Path.GetTempPath(), "bazaar-export");
}

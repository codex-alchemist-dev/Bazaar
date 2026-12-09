using Bazaar.Server.Settings;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Compliance;

/// <summary>
/// Data-subject request tools and compliance reports as a Bazaar Component (docs/design/48 section 12). It registers the request engine,
/// the access report builder, the report generator, the settings, and fail-closed defaults for the export port and the processor registry.
/// It needs a request store (<c>Bazaar.Server.Compliance.Postgres</c>), <c>IAuditLog</c> and <c>ISettingStore</c> from the host: without
/// them the engine reports itself unavailable and runs nothing. It sends nothing outward.
/// </summary>
public sealed class ComplianceComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "compliance",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["retention", "erasure", "privacy"],
        Provides: ["feature:compliance"],
        Description: "Data-subject export, deletion and access requests with due dates and audit, plus GDPR and SOC 2 style generated reports.",
        Tags: ["privacy", "compliance"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISettingContribution, ComplianceSettingContribution>();
        // The Settings pane lists nothing a module has not declared (fail closed). The owner reads and writes these four.
        services.AddClientVisibleSettings("compliance.dsr.due_days", "compliance.reports.overlay_dir");
        services.AddClientWritableSettings("compliance.dsr.due_days", "compliance.reports.overlay_dir");
        services.TryAddSingleton(TimeProvider.System);

        // Fail-closed defaults. A host that composes a real adapter or registry registers it first, or replaces these.
        services.TryAddSingleton<IDataSubjectExporter, UnavailableDataSubjectExporter>();
        services.TryAddSingleton<IProcessorRegistry, EmptyProcessorRegistry>();

        services.TryAddSingleton<IAccessReportBuilder, AccessReportBuilder>();
        services.TryAddSingleton<IComplianceReportGenerator, ComplianceReportGenerator>();
        services.TryAddSingleton<IDsrService, DsrService>();
    }
}

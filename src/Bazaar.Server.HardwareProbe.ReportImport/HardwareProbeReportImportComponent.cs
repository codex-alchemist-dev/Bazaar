using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.HardwareProbe.ReportImport;

/// <summary>
/// The CPU-Z and HWiNFO report import provider as a Bazaar Component (doc 74 section 5.4). Off by default and consent-gated: enabling
/// the module does nothing until the operator sets <c>hardware.report_import.enabled</c> and lists the directories.
/// </summary>
public sealed class HardwareProbeReportImportComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe-report-import",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["hardware-probe"],
        Provides: ["feature:hardware-probe-report-import"],
        EnabledByDefault: false,
        Description: "Imports CPU-Z and HWiNFO text reports from operator-listed directories to correct GPU facts, with the lowest confidence. Consent-gated, off by default.",
        Tags: ["hardware", "provider", "import"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IReportFileSource, DirectoryReportFileSource>();
        services.AddSingleton<IHardwareFacetProvider>(sp =>
            new ReportImportProvider(sp.GetRequiredService<IReportFileSource>(), sp.GetService<ISettingStore>(), () => sp.GetService<IHardwareProfileReader>()));
    }
}

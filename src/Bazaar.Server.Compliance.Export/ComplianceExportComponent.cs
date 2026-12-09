using Bazaar.Server.Modules.Health;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Compliance.Export;

/// <summary>
/// Composes the data-subject export: it registers <see cref="PersonalDataSubjectExporter"/> as <see cref="IDataSubjectExporter"/>. It
/// takes the place of the compliance module's fail-closed default whichever of the two modules registers first: it removes that default
/// when present, and the default's <c>TryAdd</c> skips when this module registered first. Any other exporter a host registered is kept.
/// </summary>
public sealed class ComplianceExportComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "compliance-export",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["compliance", "portability-personal", "identity-signing", "export-framework", "instance-identity"],
        Provides: ["provider:compliance-export"],
        Description: "Adapter that serves the compliance data-subject export from the portability personal-field exporter.",
        Tags: ["privacy", "compliance", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISettingContribution, ComplianceExportSettingContribution>();
        services.AddClientVisibleSettings("compliance.export.output_dir", "compliance.export.instance_id");
        services.AddClientWritableSettings("compliance.export.output_dir", "compliance.export.instance_id");
        services.TryAddSingleton<IPersonalExportOutput, DirectoryPersonalExportOutput>();

        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(IDataSubjectExporter));
        if (existing is not null && existing.ImplementationType != typeof(UnavailableDataSubjectExporter))
            return;
        if (existing is not null)
            services.Remove(existing);
        services.AddSingleton<IDataSubjectExporter, PersonalDataSubjectExporter>();
    }
}

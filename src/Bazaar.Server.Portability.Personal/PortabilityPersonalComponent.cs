using Bazaar.Server.Settings;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Portability.Personal;

/// <summary>
/// Wires the personal-field exporter (doc 44 sections 4.6 and 10) to its ports: the setting, the audit log and the GC body codec.
/// The envelope source is a provider (<c>Bazaar.Server.Portability.Personal.Postgres</c>). It needs <c>IAuditLog</c>,
/// <c>ISettingStore</c> and <c>IGcBodyCodec</c> from the host; without the source the exporter is not registered, so nothing
/// resolves to a half-wired export.
/// </summary>
public sealed class PortabilityPersonalComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "portability-personal",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["portability"],
        Provides: ["feature:portability-personal"],
        Description: "Personal-field export: ciphertext envelopes by default, plaintext only for the owner's session and the install setting.",
        Tags: ["portability", "privacy"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddSingleton<ISettingContribution, PersonalExportSettingContribution>();
        // Visible so the owner can see it is off; not client-writable (turning plaintext export on needs owner approval).
        services.AddClientVisibleSettings("portability.export.allow_plaintext_personal");
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IPersonalExportSettings, SettingStorePersonalExportSettings>();
        services.TryAddSingleton<IPersonalExportAuditSink, PersonalExportAuditSink>();
        // GC bodies open through the body codec; every other personal field opens through the contributor that owns it.
        services.TryAddSingleton<IPersonalFieldDecryptor>(sp => new ContributorPersonalFieldDecryptor(
            ActivatorUtilities.CreateInstance<GcBodyPersonalFieldDecryptor>(sp),
            sp.GetServices<IPersonalFieldContributor>()));

        // The exporter resolves only when a source is registered. A missing source is a resolution failure, never an empty export.
        services.TryAddSingleton(sp => new PersonalFieldExporter(
            sp.GetRequiredService<IPersonalFieldSource>(),
            sp.GetRequiredService<IPersonalFieldDecryptor>(),
            sp.GetRequiredService<IPersonalExportSettings>(),
            sp.GetRequiredService<IPersonalExportAuditSink>(),
            sp.GetRequiredService<TimeProvider>()));
    }
}

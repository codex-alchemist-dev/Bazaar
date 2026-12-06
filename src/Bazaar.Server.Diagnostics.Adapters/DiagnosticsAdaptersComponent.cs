using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Diagnostics.Adapters;

/// <summary>The crash diagnostics adapters component. It registers the module (DiagnosticsModule: sealer, intake, dispatcher, diagnosis, erasure and maintenance); the stores come from the diagnostics-postgres provider and the crash key port from the host.</summary>
public sealed class DiagnosticsAdaptersComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "diagnostics-adapters",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Crash intake writes audit entries and the intake factory takes the audit log as a required service (section 4.3, case A).
        DependsOn: ["audit"],
        Provides: ["diagnostics:provider:adapters"],
        Description: "Crash diagnostics adapters that handle crash submissions, file them as GitHub issues, and manage their attachments and erasure.",
        Tags: ["observability", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarDiagnosticsModule(configuration);
    }
}

using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DevSandbox.Windows;

/// <summary>
/// The component for Bazaar.Server.DevSandbox.Windows: its manifest, and the AddServices call that registers it.
/// </summary>
public sealed class DevSandboxWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dev-sandbox-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["dev-sandbox"],
        Provides: ["feature:dev-sandbox-windows"],
        Description: "Windows confinement provider for the developer sandbox, using a job object and an AppContainer with no capabilities.",
        Tags: ["coding", "security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarDevSandboxWindows();
    }
}

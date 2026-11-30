using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DevSandbox.Linux;

/// <summary>
/// The component for Bazaar.Server.DevSandbox.Linux: its manifest, and the AddServices call that registers it.
/// </summary>
public sealed class DevSandboxLinuxComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "dev-sandbox-linux",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["dev-sandbox"],
        Provides: ["feature:dev-sandbox-linux"],
        Description: "Linux confinement provider for the developer sandbox, using unshare namespaces and prlimit limits.",
        Tags: ["coding", "security", "provider"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarDevSandboxLinux();
    }
}

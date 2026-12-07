using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Watchdog.Http;

/// <summary>
/// The read API of the watchdog (docs/design/75 section 5.2): <c>GET /api/watchdog/v1/state</c>, <c>/versions</c> and <c>/boot</c>. The host
/// maps the routes. Read-only: nothing here mutates and the watchdog never acts. Without the watchdog module this adapter is not loaded
/// and the routes answer 404. It registers nothing but its health.
/// </summary>
public sealed class WatchdogHttpComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "watchdog-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["watchdog"],
        Provides: ["feature:watchdog-http"],
        EnabledByDefault: false,
        Description: "HTTP read API of the watchdog: instance liveness, fleet versions and the boot report.",
        Tags: ["monitoring", "wire", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, WatchdogHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

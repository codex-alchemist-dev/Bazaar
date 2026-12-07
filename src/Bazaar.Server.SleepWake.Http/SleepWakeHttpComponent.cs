using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.SleepWake.Http;

/// <summary>
/// The client-facing adapter of the sleep-wake module (docs/design/75 section 5.3): the state read and the force-wake and sleep-now
/// actions under <c>/api/sleepwake/v1</c>. The host maps the routes. Without the sleep-wake module this adapter is not loaded and the
/// routes answer 404. It registers nothing but its health.
/// </summary>
public sealed class SleepWakeHttpComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sleep-wake-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["sleep-wake"],
        // Without the roles module nobody holds the control grant, so the actions answer denied (default deny, doc 75 question 8).
        SoftDependsOn: ["roles"],
        Provides: ["feature:sleep-wake-http"],
        EnabledByDefault: false,
        Description: "HTTP adapter for sleep and wake: the state read plus audited, role-gated force-wake and sleep-now actions.",
        Tags: ["monitoring", "wire", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, SleepWakeHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

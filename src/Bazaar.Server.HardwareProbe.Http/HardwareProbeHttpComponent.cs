using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.HardwareProbe.Http;

/// <summary>
/// The client-facing adapter of the hardware probe (docs/design/74 section 5.6): the profile upload that answers a tier report, and the
/// owner's profile read, under <c>/api/hardware/v1</c>. The host maps the routes. Without the hardware probe module this adapter is not
/// loaded and the routes answer 404. It registers nothing but its health.
/// </summary>
public sealed class HardwareProbeHttpComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hardware-probe-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["hardware-probe"],
        Provides: ["feature:hardware-probe-http"],
        EnabledByDefault: false,
        Description: "HTTP adapter for the hardware probe: a device uploads its profile and gets its tier report; the owner reads stored profiles.",
        Tags: ["hardware", "wire", "optional"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, HardwareProbeHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
    }
}

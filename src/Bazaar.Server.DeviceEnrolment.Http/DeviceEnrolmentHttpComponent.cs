using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DeviceEnrolment.Http;

/// <summary>
/// The HTTP adapter of the device enrolment ceremony (doc 32 section 5b). Declares identity and edges only; the host maps the routes with
/// <see cref="DeviceEnrolmentEndpoints.MapBazaarDeviceEnrolmentRoutes"/>, which answer 503 until the ceremony is composed.
/// </summary>
public sealed class DeviceEnrolmentHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["device-enrolment"],
        SoftDependsOn: ["wire"],
        Provides: ["feature:device-enrolment-http"],
        Description: "HTTP adapter for device enrolment. The host maps its routes, which answer 503 until the ceremony is composed.",
        Tags: ["identity", "integration"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, DeviceEnrolmentHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Council.Http;

/// <summary>
/// The HTTP adapter of the council module. Declares identity and edges only; its routes are mapped by host composition, so this adds no registration.
/// </summary>
public sealed class CouncilHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "council-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["council"],
        Provides: ["feature:council-http"],
        Description: "HTTP adapter for the Council module. The host maps its routes; this manifest only declares the adapter.",
        Tags: ["approvals", "integration"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, CouncilHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

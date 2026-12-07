using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Support.Http;

/// <summary>
/// The client-facing HTTP adapter of the Support module (docs/design/77 sections 9 and 11.1): ticket list, thread, create, message, status,
/// assign, access and link routes, plus the open public incidents for the report form. The routes are mapped by the host. It declares
/// identity and edges only; the services it reads are the Support module's and, softly, the status module's. Without the Support module
/// this adapter is not loaded and the routes answer 404, which is how a client knows to leave the pane out.
/// </summary>
public sealed class SupportHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "support-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["support"],
        SoftDependsOn: ["status-incidents"],
        Provides: ["feature:support-http"],
        EnabledByDefault: false,
        Description: "HTTP adapter for the support module: ticket routes for the Support pane and the open public incidents for the report form.",
        Tags: ["support", "wire"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, SupportHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Http;

/// <summary>
/// The client-facing HTTP adapter of the status-incidents module (docs/design/77 sections 6, 7 and 11.2): the authoring routes of the
/// StatusIncidents pane (overview, live lint, save update, preview with a content hash, publish that checks the hash, maintenance list).
/// These are staff routes. They do not serve the public page, which stays a static snapshot on the sinks. The routes are mapped by the host.
/// Without the status-incidents module this adapter is not loaded and the routes answer 404, which is how a client leaves the pane out.
/// </summary>
public sealed class StatusIncidentsHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-incidents-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["status-incidents"],
        Provides: ["feature:status-incidents-http"],
        EnabledByDefault: false,
        Description: "HTTP adapter for the status-incidents module: overview, live lint, draft update, preview and hash-checked publish routes for the staff pane.",
        Tags: ["status", "wire"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, StatusIncidentsHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

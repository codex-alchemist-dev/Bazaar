using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Approvals.Http;

/// <summary>
/// The HTTP adapter of the approvals module. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class ApprovalsHttpComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "approvals-http",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["approvals"],
        SoftDependsOn: ["security"],
        Provides: ["feature:approvals-http"],
        Description: "HTTP adapter for the approvals module, exposing approval requests and decisions over the server's HTTP surface.",
        Tags: ["approvals", "wire"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, ApprovalsHttpEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

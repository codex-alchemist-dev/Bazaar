using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.RepoMap;

/// <summary>
/// The repo map feature: the map builder, its rules, the token counter and the ripgrep-backed search. Declares identity only;
/// the host composition (Bazaar.Server.Host) registers its services.
/// </summary>
public sealed class RepoMapComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "repo-map",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:repo-map"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Intentionally empty: the host composition registers this project's services.
    }
}

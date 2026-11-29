using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.RepoMap.Roslyn;

/// <summary>
/// The Roslyn provider that extracts C# symbols for the repo map. Declares identity only; the host composition
/// (Bazaar.Server.Host) registers its services.
/// </summary>
public sealed class RepoMapRoslynComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "repo-map-roslyn",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["provider:repo-map-roslyn"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        // Intentionally empty: the host composition registers this project's services.
    }
}

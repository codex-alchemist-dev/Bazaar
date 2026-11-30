using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Community.GitHub.Bridge;

/// <summary>
/// The bridge between the community and GitHub modules. Declares identity and edges only; its services are registered by host composition, so this adds no registration.
/// </summary>
public sealed class CommunityGitHubBridgeComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "community-github-bridge",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["community-github", "github"],
        Provides: ["feature:community-github-bridge"],
        Description: "Bridges the community module to the GitHub module, supplying tokens and opening pull requests.",
        Tags: ["community", "git"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
    }
}

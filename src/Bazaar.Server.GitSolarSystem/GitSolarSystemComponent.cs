using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.GitSolarSystem;

/// <summary>
/// The Git Solar System server module as a Bazaar Component (doc 19, Git Solar System). It owns no migration namespace and
/// has no dependencies; the feed route is mapped by the host composition.
/// </summary>
public sealed class GitSolarSystemComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "git-solar-system",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:git-solar-system"],
        // The layout comes from the Constellation and the history from the git module's reader; the module loads without them.
        SoftDependsOn: ["constellation", "git"],
        Description: "Git Solar System feed that turns repository activity into the solar-system view of projects.",
        Tags: ["git", "constellation"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<Bazaar.Host.Endpoints.IModuleEndpoints, GitSolarSystemEndpoints>();
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddBazaarGitSolarSystem();
    }
}

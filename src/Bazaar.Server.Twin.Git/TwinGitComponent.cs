using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Twin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Twin.Git;

/// <summary>
/// The forge adapter of the Digital Twin (doc 25, "Digital Twin"): follows forge changes (merged pull requests, finished CI runs)
/// and signals the Twin for the project whose repository changed. Which repository belongs to which project is the operator
/// setting <c>Bazaar:Twin:ProjectRepos:&lt;slug&gt;</c> (see <see cref="TwinProjectRepos"/>). Every end is soft: without a forge provider
/// nothing calls it, and without the Twin it does nothing.
/// </summary>
public sealed class TwinGitComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "twin-git",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["twin:source:forge"],
        SoftDependsOn: ["twin", "git", "github"],
        Description: "Signals the Digital Twin when a mapped project's repository sees a merged pull request or a finished CI run.",
        Tags: ["company", "data", "git"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddDegradationNeed(ManifestDefinition.Id, "observer", typeof(ITwinChangeSignal));

        var repos = TwinProjectRepos.From(configuration);
        services.AddSingleton(repos);
        services.AddSingleton<IForgeChangeObserver>(sp => new ForgeTwinChangeObserver(repos, () => sp.GetService<ITwinChangeSignal>()));
    }
}

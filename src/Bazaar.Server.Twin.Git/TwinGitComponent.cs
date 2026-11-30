using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Twin;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        Provides: ["twin:source:forge", "twin:source:repo-files"],
        SoftDependsOn: ["twin", "git", "github"],
        Description: "Feeds the Digital Twin from a mapped project's repository: signals merged pull requests and finished CI runs, and serves repo files, pull request states and CI results to its extractors.",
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

        // The Twin's three source ports (doc 25 WP3). Each answers nothing until the Git module and a forge provider are installed.
        // TryAdd, so a host that registered its own source keeps it.
        services.AddDegradationNeed(ManifestDefinition.Id, "sources", typeof(IGitRepositoryDirectory));
        services.TryAddSingleton<ITwinRepoFileSource>(sp => new GitTwinRepoFileSource(
            sp.GetService<IGitRepositoryDirectory>() ?? NoRepositories.Instance, repos, () => sp.GetService<IGitProvider>()));
        services.TryAddSingleton<ITwinPullRequestEventSource>(sp => new ForgeTwinPullRequestEventSource(
            sp.GetService<IGitRepositoryDirectory>() ?? NoRepositories.Instance, repos, () => sp.GetService<IForgeRegistry>()));
        services.TryAddSingleton<ITwinCiRunSource>(sp => new ForgeTwinCiRunSource(
            sp.GetService<IGitRepositoryDirectory>() ?? NoRepositories.Instance, repos, () => sp.GetService<IForgeRegistry>()));
    }
}

/// <summary>Stands in for the repository directory when the Git module is not installed: no repositories.</summary>
internal sealed class NoRepositories : IGitRepositoryDirectory
{
    public static NoRepositories Instance { get; } = new();

    public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) => Task.FromResult<GitRepositoryInfo?>(null);

    public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GitRepositoryInfo>>([]);
}

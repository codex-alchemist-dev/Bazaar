using Bazaar.Degradation;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingWorkspace;
using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Workspace;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Vault.Git;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingGit.GitHub;

/// <summary>Registration for the GitHub provider of the coding git module (the git workspace engine and its host ports).</summary>
public static class CodingGitHubServiceCollectionExtensions
{
    /// <summary>The module id, used for the degraded-part report.</summary>
    private const string _module = "coding-git-github";

    /// <summary>
    /// Binds the coding git ports to the GitHub workspace: the repository directory over <c>Coding:Workspace:Repos</c>, the repository source and the
    /// <see cref="ICodingRepoDirectory"/> adapter, the <see cref="GitWorkspace"/>, the <see cref="ICodingGitEngine"/> and the
    /// <see cref="IHostPushPort"/>. Every registration is TryAdd, so a host registration made first wins; dependencies resolve lazily.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The host configuration the harness reads (<c>Coding:Workspace:*</c>; the pull request web address is <c>Bazaar:GitHub:WebBaseAddress</c>).</param>
    /// <param name="workspaceRootOf">Returns the root the host GitWorkspace was configured with, at resolution time.</param>
    public static IServiceCollection AddBazaarCodingGitHub(
        this IServiceCollection services,
        IConfiguration configuration,
        Func<IServiceProvider, string> workspaceRootOf)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(workspaceRootOf);

        // The operator's repos are also the git directory in production, so the engine's registered-clone marker, the push
        // credential source and the coding repo source all read the same installation and repository (TryAdd: a host
        // registration made first still wins).
        // Every consumer of the git directory already treats it as optional (null means "use Coding:Workspace:Repos"), so it is null
        // when the workspace module's options are not there.
        services.TryAddSingletonOrNull<IGitRepositoryDirectory>(
            _module,
            "repo-directory",
            [typeof(CodingWorkspaceOptions)],
            sp => new CodingWorkspaceRepoDirectory(sp.GetRequiredService<CodingWorkspaceOptions>()));
        services.AddBazaarCodingWorkspaceSources(configuration);

        // The workspace reads its root from the host, so the two cannot disagree. A work-share layout, when bound, supplies the
        // per-agent root (doc 16).
        // The push host is the host of the operator's web address (doc 21, "Push origin" [PROPOSED]): one address makes a
        // GitHub Enterprise Server or a test double both the API root and the push host. The https floor stays in the workspace.
        var pushHosts = PushHostsFor(configuration);
        services.TryAddSingleton(sp => new GitWorkspaceOptions { RootPath = workspaceRootOf(sp), GitHubHosts = pushHosts });

        // The workspace is optional for its consumers: null when the git module's provider is not installed, and the engine and
        // push port below then answer "unavailable" instead of running a git operation.
        services.TryAddSingletonOrNull(
            _module,
            "git-workspace",
            [typeof(IGitProvider), typeof(GitWorkspaceOptions)],
            sp => new GitWorkspace(
                sp.GetRequiredService<IGitProvider>(),
                sp.GetRequiredService<GitWorkspaceOptions>(),
                sp.GetService<IWorkShareLayout>() is { } layout ? new WorkShareLayoutRootResolver(layout) : null));

        services.TryAddSingletonOrUnavailable<ICodingGitEngine>(
            _module,
            "git-engine",
            [typeof(GitWorkspace), typeof(IGitProvider), typeof(ICodingRepoDirectory)],
            sp => new GitWorkspaceCodingGitEngine(
                sp.GetRequiredService<GitWorkspace>(),
                workspaceRootOf(sp),
                sp.GetRequiredService<ICodingRepoDirectory>(),
                sp.GetService<IWorkShareLayout>()),
            part => new UnavailableCodingGitEngine(part));

        services.TryAddSingletonOrUnavailable<IHostPushPort>(
            _module,
            "host-push",
            [typeof(GitWorkspace), typeof(IGitProvider), typeof(IForgeRegistry), typeof(ICodingRepoDirectory)],
            sp => new GitWorkspaceHostPushPort(
                sp.GetRequiredService<GitWorkspace>(),
                workspaceRootOf(sp),
                sp.GetRequiredService<IForgeRegistry>(),
                sp.GetRequiredService<ICodingRepoDirectory>(),
                GitHubEndpointSettings.ParseWebBaseAddress(configuration[GitHubEndpointSettings.WebBaseAddressKey]).AbsoluteUri,
                sp.GetService<IWorkShareLayout>()),
            part => new UnavailableHostPushPort(part));

        return services;
    }

    /// <summary>The one host whose https origin may receive the push credential: the host of <c>Bazaar:GitHub:WebBaseAddress</c> (default <c>github.com</c>; doc 21, "Push origin" [PROPOSED]).</summary>
    public static IReadOnlyList<string> PushHostsFor(IConfiguration configuration)
    {
        var web = GitHubEndpointSettings.ParseWebBaseAddress(configuration[GitHubEndpointSettings.WebBaseAddressKey]);
        return [web.Host];
    }

    /// <summary>
    /// Reads <c>Coding:Harness:Git:AppNoreplyEmail</c> and the agent display names, validates them (throws naming the key) and binds
    /// <see cref="IAgentGitIdentity"/>. A registration made first wins (TryAdd).
    /// </summary>
    public static IServiceCollection AddBazaarCodingGitIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var options = new AgentGitIdentityOptions { AppNoreplyEmail = configuration[AgentGitIdentityOptions.AppNoreplyEmailKey] };
        options.Validate();
        var names = configuration.GetSection(AgentGitIdentityOptions.SectionName + ":AgentNames").GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .ToDictionary(c => c.Key, c => c.Value!, StringComparer.OrdinalIgnoreCase);
        services.TryAddSingleton(options);
        services.TryAddSingleton<IAgentDisplayNames>(sp => new StoreBackedAgentDisplayNames(new ConfiguredAgentDisplayNames(names), sp.GetService<Bazaar.Server.Agents.Data.IAgentStore>()));
        services.TryAddSingleton<IAgentGitIdentity>(sp => new ConfiguredAgentGitIdentity(
            sp.GetRequiredService<IAgentDisplayNames>(),
            sp.GetRequiredService<AgentGitIdentityOptions>()));
        return services;
    }
}

/// <summary>The git engine when the git module's provider or the repository directory is not installed. Every operation fails with <see cref="PartUnavailableException"/>.</summary>
/// <param name="part">What is missing.</param>
internal sealed class UnavailableCodingGitEngine(DegradedPart part) : ICodingGitEngine
{
    /// <inheritdoc />
    public Task AddWorktreeAsync(AddWorktreeRequest request, CancellationToken cancellationToken) => throw new PartUnavailableException(part);

    /// <inheritdoc />
    public Task<CommitId> CommitAsync(EngineCommitRequest request, CancellationToken cancellationToken) => throw new PartUnavailableException(part);

    /// <inheritdoc />
    public Task<GitDiff> DiffAgainstBaseAsync(string worktreePath, string baseBranch, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
}

/// <summary>The push port when the git provider, the forge registry or the repository directory is not installed. A push fails with <see cref="PartUnavailableException"/>; nothing is pushed.</summary>
/// <param name="part">What is missing.</param>
internal sealed class UnavailableHostPushPort(DegradedPart part) : IHostPushPort
{
    /// <inheritdoc />
    public Task<PullRequestRef> PushDraftPrAsync(HostPushRequest request, CancellationToken cancellationToken) => throw new PartUnavailableException(part);
}

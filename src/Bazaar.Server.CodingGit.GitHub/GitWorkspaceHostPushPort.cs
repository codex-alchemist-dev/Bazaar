using Bazaar.Server.CodingGit;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.GitHub.Workspace;
using Bazaar.Server.Identity.GitHubApp;
using ForgeBranch = Bazaar.Server.Git.BranchName;
using ForgeOpenPrRequest = Bazaar.Server.Git.OpenPrRequest;
using ForgeRepo = Bazaar.Server.Git.RepoRef;
using IForgeRegistry = Bazaar.Server.Git.IForgeRegistry;
using ModulePullRequest = Bazaar.Server.CodingGit.PullRequestRef;

namespace Bazaar.Server.CodingGit.GitHub;

/// <summary>
/// Binds the harness's <see cref="IHostPushPort"/> to <see cref="GitWorkspace"/> and the GitHub forge provider (doc 21, doc 52). The push
/// credential is leased by the host's git credential source for this push only, narrowed to the one repository, and never leaves the host. The pull request is
/// opened through <see cref="Bazaar.Server.Git.IForgeProvider.OpenDraftPrAsync"/> for <c>github</c>, which only creates drafts, against the repository's default branch.
/// </summary>
public sealed class GitWorkspaceHostPushPort : IHostPushPort
{

    private readonly GitWorkspace _workspace;
    private readonly string _root;
    private readonly IForgeRegistry _forges;
    private readonly ICodingRepoDirectory _repos;
    private readonly string _webBase;
    private readonly IWorkShareLayout? _layout;

    /// <summary>Creates the port.</summary>
    /// <param name="workspace">The host workspace.</param>
    /// <param name="workspaceRoot">The same root the workspace was configured with.</param>
    /// <param name="forges">The forge registry; its GitHub provider opens the draft pull request.</param>
    /// <param name="repos">Repository lookup.</param>
    /// <param name="webBase">The GitHub web address used to build the pull request URL; null means the <see cref="GitHubEndpointSettings.DefaultWebBaseAddress"/>.</param>
    /// <param name="layout">Per-agent work-share roots; null keeps the single global root. It must be the layout the workspace and the git engine were given, because the worktree is under the agent's own work share.</param>
    public GitWorkspaceHostPushPort(
        GitWorkspace workspace,
        string workspaceRoot,
        IForgeRegistry forges,
        ICodingRepoDirectory repos,
        string? webBase = null,
        IWorkShareLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentNullException.ThrowIfNull(forges);
        ArgumentNullException.ThrowIfNull(repos);
        _workspace = workspace;
        _root = Path.GetFullPath(workspaceRoot);
        _forges = forges;
        _repos = repos;
        _webBase = (webBase ?? GitHubEndpointSettings.DefaultWebBaseAddress.AbsoluteUri).TrimEnd('/');
        _layout = layout;
    }

    /// <inheritdoc />
    public async Task<ModulePullRequest> PushDraftPrAsync(HostPushRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var binding = await _repos.FindAsync(request.Repo.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new CodingGitException(CodingGitError.InvalidRequest, "The repository is not known to the host.");

        var taskId = request.Branch.TaskSlug;
        // The worktree is under the agent's own work share when a layout is bound (the engine created it there); the workspace refuses any other path.
        var root = _layout is null ? _root : Path.GetFullPath(_layout.GetWorktreeRoot(request.AgentId));
        var worktree = new TaskWorktree(request.Repo.Id, taskId, request.Branch.Value, Path.Combine(root, request.Repo.Id, taskId), _layout is null ? null : request.AgentId);

        // The coding repository binding knows its installation, so the credential source leases for it, for the push and for the pull request alike.
        // The agent's own App signs the lease (doc 14: one App per agent); without this scope the credential source asks for no agent and no token is minted.
        using var agent = GitHubAgentScope.Use(request.AgentId);
        using var installation = GitHubInstallationScope.Use(binding.InstallationId);

        await _workspace.PushAsync(worktree, cancellationToken).ConfigureAwait(false);

        var pr = await _forges.Resolve("github").OpenDraftPrAsync(
            new ForgeOpenPrRequest(
                new ForgeRepo("github", binding.Owner + "/" + binding.Repo),
                new ForgeBranch(request.Branch.Value),
                new ForgeBranch(request.Repo.DefaultBranch),
                request.Title,
                request.Body),
            cancellationToken).ConfigureAwait(false);

        return new ModulePullRequest(request.Repo.Id, (int)pr.Pr.Number, $"{_webBase}/{binding.Owner}/{binding.Repo}/pull/{pr.Pr.Number}", pr.Draft);
    }
}

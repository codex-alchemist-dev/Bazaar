using Bazaar.Server.CodingWorkspace;
using Bazaar.Server.Git;

namespace Bazaar.Server.CodingGit.GitHub;

/// <summary>
/// The host's <see cref="IGitRepositoryDirectory"/> over the operator's <c>Coding:Workspace:Repos</c> list. The coding
/// harness, the git engine (the registered-clone marker) and the credential source all read the same entries, so an agent's
/// push leases a token for the installation and repository the operator configured. Entries that are not a complete GitHub
/// binding (id, owner, name, absolute clone path, positive installation and repository ids) are left out, so they fail closed.
/// </summary>
public sealed class CodingWorkspaceRepoDirectory : IGitRepositoryDirectory
{
    private readonly IReadOnlyList<GitRepositoryInfo> _repos;

    public CodingWorkspaceRepoDirectory(CodingWorkspaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _repos = options.Repos
            .Where(IsComplete)
            .Select(r => new GitRepositoryInfo(
                r.Id!,
                new Bazaar.Server.Git.RepoRef("github", $"{r.Owner}/{r.Name}"),
                r.ClonePath!,
                r.InstallationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                r.RepositoryId.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .OrderBy(static info => info.Repo.Provider, StringComparer.Ordinal)
            .ThenBy(static info => info.Repo.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult(_repos.FirstOrDefault(r => string.Equals(r.RepositoryId, repositoryId, StringComparison.OrdinalIgnoreCase)));

    /// <inheritdoc />
    public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) => Task.FromResult(_repos);

    private static bool IsComplete(CodingRepoOptions r) =>
        !string.IsNullOrWhiteSpace(r.Id)
        && !string.IsNullOrWhiteSpace(r.Owner)
        && !string.IsNullOrWhiteSpace(r.Name)
        && !string.IsNullOrWhiteSpace(r.ClonePath)
        && Path.IsPathFullyQualified(r.ClonePath)
        && r.InstallationId > 0
        && r.RepositoryId > 0;
}

using Bazaar.Server.Git;
using Bazaar.Server.Twin;

namespace Bazaar.Server.Twin.Git;

/// <summary>Finds the registered repository that holds a project (the operator map in <see cref="TwinProjectRepos"/>, then the repository directory).</summary>
internal static class TwinProjectRepo
{
    public static async Task<GitRepositoryInfo?> FindAsync(
        IGitRepositoryDirectory directory, TwinProjectRepos repos, string projectId, CancellationToken ct)
    {
        if (repos.RepoOf(projectId) is not { } fullName)
        {
            return null;
        }

        var all = await directory.ListAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(r => string.Equals(r.Repo.FullName, fullName, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Reads a file of a project's repository at the clone's current head (doc 25 Digital Twin sources: repo and project files, via the
/// Git port). Answers null for a project with no mapped repository, a repository with no clone, or a file that is not there.
/// </summary>
public sealed class GitTwinRepoFileSource(
    IGitRepositoryDirectory directory, TwinProjectRepos repos, Func<IGitProvider?> git) : ITwinRepoFileSource
{
    /// <inheritdoc />
    public async Task<TwinRepoFile?> ReadAsync(string projectId, string path, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (git() is not { } provider
            || await TwinProjectRepo.FindAsync(directory, repos, projectId, ct).ConfigureAwait(false) is not { } repo
            || string.IsNullOrWhiteSpace(repo.LocalClonePath))
        {
            return null;
        }

        try
        {
            var commit = await provider.ResolveCommitAsync(repo.LocalClonePath, "HEAD", ct).ConfigureAwait(false);
            var text = await provider.ReadTextAsync(repo.LocalClonePath, commit, path, ct).ConfigureAwait(false);
            return new TwinRepoFile(commit, text);
        }
        catch (Exception ex) when (ex is GitOperationException or FileNotFoundException)
        {
            // The file is not in the tree, or the clone has no head yet: nothing to read.
            return null;
        }
    }
}

/// <summary>
/// The pull request state of a project's repository, from the forge (doc 25 sources: PR events). The forge lists a PR's last update,
/// not its history, so each PR yields one event for its current state (<c>opened</c>, or <c>closed</c> with the merged flag) at that
/// time, which is what the state extractor needs. Pages are capped so a big repository cannot stall a rebuild.
/// </summary>
public sealed class ForgeTwinPullRequestEventSource(
    IGitRepositoryDirectory directory, TwinProjectRepos repos, Func<IForgeRegistry?> forges, int maxPages = 5) : ITwinPullRequestEventSource
{
    private const int _pageSize = 100;

    /// <inheritdoc />
    public async Task<IReadOnlyList<PullRequestEventFact>> ListAsync(string projectId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (forges() is not { } registry || await TwinProjectRepo.FindAsync(directory, repos, projectId, ct).ConfigureAwait(false) is not { } repo)
        {
            return [];
        }

        var forge = registry.Resolve(repo.Repo.Provider);
        var events = new List<PullRequestEventFact>();
        for (var page = 1; page <= maxPages; page++)
        {
            var result = await forge.ListPrsAsync(repo.Repo, new ListPrsQuery(null, page, _pageSize), ct).ConfigureAwait(false);
            foreach (var pr in result.Items)
            {
                var node = $"{pr.Pr.Provider}:{pr.Pr.FullName}#{pr.Pr.Number}";
                var merged = pr.State == PrState.Merged;
                var action = pr.State == PrState.Open ? "opened" : "closed";
                events.Add(new PullRequestEventFact($"{node}:{action}:{merged}", node, action, merged, pr.UpdatedAt, pr.HeadSha));
            }

            if (!result.HasMore)
            {
                break;
            }
        }

        return events;
    }
}

/// <summary>
/// The latest CI result of a project, from the forge (doc 25 sources: CI events). The forge port lists checks per pull request, not runs,
/// so the source takes the checks of the most recently updated merged PR's head: one run per check name (the name is the run id, so a
/// later rebuild replaces the earlier result), dated at the PR's last update. A check that has not finished is left out.
/// </summary>
public sealed class ForgeTwinCiRunSource(
    IGitRepositoryDirectory directory, TwinProjectRepos repos, Func<IForgeRegistry?> forges) : ITwinCiRunSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<TwinCiRun>> ListAsync(string projectId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (forges() is not { } registry || await TwinProjectRepo.FindAsync(directory, repos, projectId, ct).ConfigureAwait(false) is not { } repo)
        {
            return [];
        }

        var forge = registry.Resolve(repo.Repo.Provider);
        var merged = await forge.ListPrsAsync(repo.Repo, new ListPrsQuery(PrState.Merged, 1, 20), ct).ConfigureAwait(false);
        if (merged.Items.OrderByDescending(p => p.UpdatedAt).FirstOrDefault() is not { } latest)
        {
            return [];
        }

        var checks = await forge.GetChecksAsync(latest.Pr, latest.HeadSha, ct).ConfigureAwait(false);
        return [.. checks
            .Where(c => c.State is CheckState.Success or CheckState.Failure)
            .Select(c => new TwinCiRun(c.Name, latest.UpdatedAt, c.State == CheckState.Success))];
    }
}

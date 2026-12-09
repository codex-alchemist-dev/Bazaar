using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Ingress;

namespace Bazaar.Server.GitHub.Pr;

/// <summary>Finds a merged PR in the <c>github_pr</c> read model by repository name and number (doc 21, merged-PR facts).</summary>
public interface IGitHubMergedPrLookup
{
    /// <summary>The stored <c>merged_at</c> and author login of the PR, or null when the PR is unknown or has no <c>merged_at</c>.</summary>
    Task<ForgeMergedPr?> FindMergedAsync(string repoFullName, int number, CancellationToken cancellationToken);
}

/// <summary>Used when there is no database: nothing is stored, so nothing is found.</summary>
public sealed class NoGitHubMergedPrLookup : IGitHubMergedPrLookup
{
    public Task<ForgeMergedPr?> FindMergedAsync(string repoFullName, int number, CancellationToken cancellationToken) => Task.FromResult<ForgeMergedPr?>(null);
}

/// <summary>
/// The neutral view of the GitHub module for followers such as the outcome ledger: merged PR lookups and agent resolution, both for the
/// <c>github</c> provider only. The agent directory is the one the PR service uses.
/// </summary>
public sealed class GitHubForgePrDirectory(IGitHubMergedPrLookup lookup, IGitHubGcDirectory directory) : IForgeMergedPrLookup, IForgeAgentDirectory
{
    private const string _provider = "github";

    /// <inheritdoc />
    public Task<ForgeMergedPr?> FindMergedAsync(string provider, string repoFullName, int number, CancellationToken ct) =>
        provider == _provider ? lookup.FindMergedAsync(repoFullName, number, ct) : Task.FromResult<ForgeMergedPr?>(null);

    /// <inheritdoc />
    public Task<Guid?> ResolveAgentAsync(string provider, string login, CancellationToken ct) =>
        provider == _provider ? directory.ResolveAgentAsync(login, ct) : Task.FromResult<Guid?>(null);
}

using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;

namespace Bazaar.Server.GitHub.Tests.Support;

/// <summary>
/// One double for the forge side of the GitHub feature: the neutral <see cref="IForgeProvider"/> for <c>github</c>, the
/// <see cref="IForgeRegistry"/> that resolves to it and the GitHub-only <see cref="IGitHubEventsSource"/>. It records the
/// <see cref="GitHubInstallationScope.Current"/> seen at each call, which is how the tests check that a caller leased for its own
/// installation.
/// </summary>
internal sealed class FakeForge : IForgeProvider, IForgeRegistry, IGitHubEventsSource
{
    public const string DefaultHead = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";

    public string Head { get; set; } = DefaultHead;

    public bool RepoVisible { get; set; } = true;

    /// <summary>When set, the files call throws as if the head moved while the provider listed them.</summary>
    public string? MovedDuringFiles { get; set; }

    public IReadOnlyList<PrFile> Files { get; set; } = [new PrFile("src/a.cs", "modified", 3, 2, "@@ -1,2 +1,3 @@\n a\n-b\n+c\n+d\n@@ -10 +11 @@\n-x\n+y", false)];

    public IReadOnlyList<CheckRun> Checks { get; set; } = [new CheckRun("ci", CheckState.Success, DefaultHead, null)];

    public List<(PrRef Pr, ReviewRequest Review)> Reviews { get; } = [];

    public List<long?> InstallationsSeen { get; } = [];

    public List<PrRef> PrsSeen { get; } = [];

    public List<string> CheckedHeads { get; } = [];

    public int FileCalls { get; private set; }

    public int Calls { get; private set; }

    public string ProviderId => "github";

    public IReadOnlyCollection<string> ProviderIds => [ProviderId];

    public IForgeProvider Resolve(string providerId) =>
        providerId == ProviderId ? this : throw new UnknownForgeProviderException(providerId);

    public IForgeMergeExecutor ResolveMergeExecutor(string providerId) => throw new NotSupportedException("The feature never merges through the registry here.");

    public Task<PrSummary> OpenDraftPrAsync(OpenPrRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The tools must never open PRs.");

    public Task<PagedResult<PrSummary>> ListPrsAsync(RepoRef repo, ListPrsQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<PrDetail> GetPrAsync(PrRef pr, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<PrFile>> GetPrFilesAsync(PrRef pr, string headSha, CancellationToken cancellationToken)
    {
        Seen(pr);
        FileCalls++;
        if (MovedDuringFiles is { } moved)
        {
            throw new GitHubHeadMovedException(pr.Number, headSha, moved);
        }

        return Task.FromResult(Files);
    }

    public Task<IReadOnlyList<CheckRun>> GetChecksAsync(PrRef pr, string headSha, CancellationToken cancellationToken)
    {
        Seen(pr);
        CheckedHeads.Add(headSha);
        return Task.FromResult(Checks);
    }

    public Task<string> GetHeadShaAsync(PrRef pr, CancellationToken cancellationToken)
    {
        Seen(pr);
        return Task.FromResult(Head);
    }

    public Task PostReviewAsync(PrRef pr, ReviewRequest request, CancellationToken cancellationToken)
    {
        Seen(pr);
        Reviews.Add((pr, request));
        return Task.CompletedTask;
    }

    public Task<RepositoryEventsPage> ListRepositoryEventsAsync(RepositoryEventsRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<string> GetRepositoryNodeIdAsync(string owner, string repo, CancellationToken cancellationToken)
    {
        Calls++;
        InstallationsSeen.Add(GitHubInstallationScope.Current);
        return RepoVisible ? Task.FromResult("R_1") : throw new GitHubApiException(System.Net.HttpStatusCode.NotFound, "not found");
    }

    private void Seen(PrRef pr)
    {
        Calls++;
        PrsSeen.Add(pr);
        InstallationsSeen.Add(GitHubInstallationScope.Current);
    }
}

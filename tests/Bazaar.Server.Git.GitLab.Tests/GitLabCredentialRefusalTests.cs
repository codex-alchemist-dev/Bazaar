using Bazaar.Server.Git.GitLab.Tests.Support;

namespace Bazaar.Server.Git.GitLab.Tests;

/// <summary>With no credential bound, a GitLab call is refused with a typed error before any request leaves the server (doc 52, fail closed).</summary>
public class GitLabCredentialRefusalTests
{
    [Fact]
    public async Task With_no_bound_credential_a_read_is_refused_and_no_request_is_sent()
    {
        var http = new FakeGitLab();
        var provider = new GitLabForgeProvider(new HttpClient(http), UnboundGitCredentialSource.Instance);

        var ex = await Assert.ThrowsAsync<GitCredentialUnavailableException>(
            () => provider.GetPrAsync(new PrRef("gitlab", "group/sub/project", 42), CancellationToken.None));

        Assert.Equal("gitlab", ex.Repo.Provider);
        Assert.Equal("group/sub/project", ex.Repo.FullName);
        Assert.Equal(GitOperation.Read, ex.Operation);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task With_no_bound_credential_open_draft_is_refused_at_its_search_and_no_request_is_sent()
    {
        var http = new FakeGitLab();
        var provider = new GitLabForgeProvider(new HttpClient(http), UnboundGitCredentialSource.Instance);
        var request = new OpenPrRequest(
            new RepoRef("gitlab", "group/sub/project"),
            new BranchName("feature/x"),
            new BranchName("main"),
            "Add thing",
            "The body");

        var ex = await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => provider.OpenDraftPrAsync(request, CancellationToken.None));

        Assert.Equal(GitOperation.Read, ex.Operation);
        Assert.Empty(http.Requests);
    }
}

using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.Host.Coding;

namespace Bazaar.Server.Host.Tests.Coding;

public class GitHubRepoCredentialSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly RepoRef Widgets = new("github", "acme/widgets");

    [Fact]
    public async Task A_fetch_leases_a_read_token_narrowed_to_the_registered_repository()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using var credential = await source.LeaseAsync(Widgets, GitOperation.Read, Ct);

        Assert.Equal("x-access-token", credential.Username);
        Assert.Equal("token-for-read", credential.Reveal());
        var scope = Assert.Single(tokens.Scopes);
        Assert.Equal(4242, scope.InstallationId);
        Assert.Equal([9001L], scope.RepositoryIds);
        Assert.Equal("read", scope.Permissions["contents"]);
    }

    [Fact]
    public async Task A_push_leases_a_write_token()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using var credential = await source.LeaseAsync(Widgets, GitOperation.Push, Ct);

        Assert.Equal("write", Assert.Single(tokens.Scopes).Permissions["contents"]);
        Assert.Equal("token-for-write", credential.Reveal());
    }

    [Fact]
    public async Task An_unregistered_repository_is_refused_before_any_token_is_asked_for()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        await Assert.ThrowsAsync<InvalidOperationException>(() => source.LeaseAsync(new RepoRef("github", "other/repo"), GitOperation.Read, Ct));

        Assert.Empty(tokens.Scopes);
    }

    [Fact]
    public async Task Without_a_directory_the_lease_fails_clearly()
    {
        var source = new GitHubRepoCredentialSource(null, new FakeTokens());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => source.LeaseAsync(Widgets, GitOperation.Read, Ct));
        Assert.Contains("repository directory", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gitlab_repository_is_refused_and_no_github_token_is_asked_for()
    {
        // Same name as a registered GitHub repository, but another forge: the GitHub App token must never reach it.
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        var ex = await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => source.LeaseAsync(new RepoRef("gitlab", "acme/widgets"), GitOperation.Push, Ct));

        Assert.Equal("gitlab", ex.Repo.Provider);
        Assert.Equal(GitOperation.Push, ex.Operation);
        Assert.Empty(tokens.Scopes);
    }

    private sealed class Directory : IGitRepositoryDirectory
    {
        public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) => Task.FromResult<GitRepositoryInfo?>(null);

        public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitRepositoryInfo>>([new GitRepositoryInfo("repo-1", Widgets, "/tmp/widgets", "4242", "9001")]);
    }

    private sealed class FakeTokens : IGitHubTokenProvider
    {
        public List<GitHubTokenScope> Scopes { get; } = [];

        public Task<GitHubToken> GetTokenAsync(GitHubTokenScope scope, CancellationToken cancellationToken)
        {
            Scopes.Add(scope);
            var value = scope.Permissions["contents"] == "write" ? "token-for-write" : "token-for-read";
            return Task.FromResult(new GitHubToken(value, DateTimeOffset.UtcNow.AddMinutes(5)));
        }
    }
}

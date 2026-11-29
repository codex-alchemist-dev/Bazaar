using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.Host.Coding;
using Microsoft.Extensions.DependencyInjection;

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
        // Least privilege: a fetch keeps exactly the contents scope it always had.
        Assert.Equal(new Dictionary<string, string> { ["contents"] = "read" }, scope.Permissions);
    }

    [Fact]
    public async Task A_forge_read_adds_only_the_pull_request_checks_and_status_reads()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using var credential = await source.LeaseAsync(Widgets, GitOperation.ForgeRead, Ct);

        Assert.Equal(
            new Dictionary<string, string> { ["contents"] = "read", ["pull_requests"] = "read", ["checks"] = "read", ["statuses"] = "read" },
            Assert.Single(tokens.Scopes).Permissions);
    }

    [Fact]
    public async Task A_forge_write_adds_only_pull_request_write()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using var credential = await source.LeaseAsync(Widgets, GitOperation.ForgeWrite, Ct);

        Assert.Equal(
            new Dictionary<string, string> { ["contents"] = "write", ["pull_requests"] = "write" },
            Assert.Single(tokens.Scopes).Permissions);
    }

    [Fact]
    public async Task A_push_leases_a_write_token()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using var credential = await source.LeaseAsync(Widgets, GitOperation.Push, Ct);

        // Least privilege: a push keeps exactly the contents scope it always had.
        Assert.Equal(new Dictionary<string, string> { ["contents"] = "write" }, Assert.Single(tokens.Scopes).Permissions);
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
    public async Task An_open_installation_scope_leases_for_that_installation_narrowed_to_the_known_repository()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using (GitHubInstallationScope.Use(5150))
        {
            using var credential = await source.LeaseAsync(Widgets, GitOperation.Read, Ct);
            Assert.Equal("token-for-read", credential.Reveal());
        }

        var scope = Assert.Single(tokens.Scopes);
        Assert.Equal(5150, scope.InstallationId);
        Assert.Equal([9001L], scope.RepositoryIds);
    }

    [Fact]
    public async Task An_open_installation_scope_needs_no_directory_entry_and_asks_for_no_repository_ids()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(null, tokens);

        using (GitHubInstallationScope.Use(5150))
        {
            using var credential = await source.LeaseAsync(new RepoRef("github", "other/repo"), GitOperation.Push, Ct);
            Assert.Equal("token-for-write", credential.Reveal());
        }

        var scope = Assert.Single(tokens.Scopes);
        Assert.Equal(5150, scope.InstallationId);
        Assert.Empty(scope.RepositoryIds);
    }

    [Fact]
    public async Task An_installation_scope_never_lets_a_github_token_reach_another_forge()
    {
        var tokens = new FakeTokens();
        var source = new GitHubRepoCredentialSource(new Directory(), tokens);

        using (GitHubInstallationScope.Use(5150))
        {
            await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => source.LeaseAsync(new RepoRef("gitlab", "acme/widgets"), GitOperation.Read, Ct));
        }

        Assert.Empty(tokens.Scopes);
    }

    [Fact]
    public async Task The_host_binds_the_source_without_the_coding_harness_and_a_prior_binding_wins()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IGitHubTokenProvider>(new FakeTokens());
        services.AddSingleton<IGitRepositoryDirectory>(new Directory());
        services.AddBazaarGitHubCredentialSource();
        using var provider = services.BuildServiceProvider();

        var source = provider.GetRequiredService<IGitCredentialSource>();
        using var credential = await source.LeaseAsync(Widgets, GitOperation.Read, Ct);
        Assert.IsType<GitHubRepoCredentialSource>(source);
        Assert.Equal("token-for-read", credential.Reveal());

        var unbound = new ServiceCollection();
        unbound.AddSingleton<IGitCredentialSource>(UnboundGitCredentialSource.Instance);
        unbound.AddBazaarGitHubCredentialSource();
        using var other = unbound.BuildServiceProvider();
        Assert.Same(UnboundGitCredentialSource.Instance, other.GetRequiredService<IGitCredentialSource>());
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

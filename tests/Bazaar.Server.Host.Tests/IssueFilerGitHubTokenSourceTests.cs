using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.IssueFiler;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Tests;

public class IssueFilerGitHubTokenSourceTests
{
    [Fact]
    public async Task Unset_identity_throws_so_the_sink_reports_token_unavailable()
    {
        var source = new IssueFilerGitHubTokenSource(new Provider(), Options.Create(new IssueFilerOptions()));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.GetTokenAsync("acme/repo", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_set_identity_asks_for_issue_write_on_the_one_repository_as_the_service_principal()
    {
        var provider = new Provider();
        var source = new IssueFilerGitHubTokenSource(provider, Options.Create(new IssueFilerOptions { GitHubInstallationId = 42, GitHubActAs = "service:issue-filer" }));

        var token = await source.GetTokenAsync("acme/repo", TestContext.Current.CancellationToken);

        Assert.Equal("tok", token);
        Assert.Equal(42, provider.Seen!.InstallationId);
        Assert.Equal("service:issue-filer", provider.Seen.AgentId);
        Assert.Equal(["repo"], provider.Seen.RepositoryNames);
        Assert.Equal("write", provider.Seen.Permissions["issues"]);
    }

    private sealed class Provider : IGitHubTokenProvider
    {
        public GitHubTokenScope? Seen { get; private set; }

        public Task<GitHubToken> GetTokenAsync(GitHubTokenScope scope, CancellationToken cancellationToken)
        {
            Seen = scope;
            return Task.FromResult(new GitHubToken("tok", DateTimeOffset.MaxValue));
        }
    }
}

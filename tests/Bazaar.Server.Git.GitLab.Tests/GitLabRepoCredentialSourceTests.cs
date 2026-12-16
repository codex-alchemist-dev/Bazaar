using Bazaar.Server.Identity.GitLab;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Git.GitLab.Tests;

/// <summary>The GitLab credential source and the forge routing in front of it (doc 52 token seam; doc 21 "GitLab credentials" [PROPOSED]).</summary>
public class GitLabRepoCredentialSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly RepoRef _project = new("gitlab", "group/sub/project");

    private sealed class FakePort : IGitLabTokenPort
    {
        public List<(string Agent, string Project)> Asked { get; } = [];

        public Exception? Fail { get; set; }

        public ValueTask<IdentityGitLabToken> GetTokenAsync(string agentId, string projectPath, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            Asked.Add((agentId, projectPath));
            return Fail is null
                ? ValueTask.FromResult(new IdentityGitLabToken("glpat-" + agentId, DateTimeOffset.UtcNow.Add(lifetime)))
                : throw Fail;
        }
    }

    private sealed class MarkerSource(string secret) : IGitCredentialSource
    {
        public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken) =>
            Task.FromResult(new GitCredential("x-access-token", secret, DateTimeOffset.UtcNow.AddMinutes(5)));
    }

    [Fact]
    public async Task A_lease_inside_an_agent_scope_asks_identity_for_that_agents_token_on_that_project()
    {
        var port = new FakePort();
        var source = new GitLabRepoCredentialSource(port);

        using var scope = GitLabAgentScope.Use("agent-a");
        using var credential = await source.LeaseAsync(_project, GitOperation.Push, Ct);

        Assert.Equal("glpat-agent-a", credential.Reveal());
        Assert.Equal("oauth2", credential.Username);
        Assert.Equal(("agent-a", "group/sub/project"), Assert.Single(port.Asked));
    }

    [Fact]
    public async Task Without_an_agent_scope_or_a_port_no_token_is_asked_for_and_the_lease_is_refused()
    {
        var port = new FakePort();
        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => new GitLabRepoCredentialSource(port).LeaseAsync(_project, GitOperation.Read, Ct));
        Assert.Empty(port.Asked);

        using var scope = GitLabAgentScope.Use("agent-a");
        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => new GitLabRepoCredentialSource(null).LeaseAsync(_project, GitOperation.Read, Ct));
    }

    [Fact]
    public async Task The_owner_scope_uses_the_owner_merge_credential_even_inside_an_agent_scope()
    {
        var port = new FakePort();
        var source = new GitLabRepoCredentialSource(port);

        using var agent = GitLabAgentScope.Use("agent-a");
        using var owner = OwnerCredentialScope.Use();
        using var credential = await source.LeaseAsync(_project, GitOperation.ForgeWrite, Ct);

        Assert.Equal("glpat-owner-merge", credential.Reveal());
        Assert.Equal(("owner-merge", "group/sub/project"), Assert.Single(port.Asked));
    }

    [Fact]
    public async Task An_identity_refusal_becomes_one_typed_error_that_carries_no_token()
    {
        var port = new FakePort { Fail = new InvalidOperationException("Project 'x' is outside the lease for agent 'agent-a'.") };
        using var scope = GitLabAgentScope.Use("agent-a");

        var ex = await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => new GitLabRepoCredentialSource(port).LeaseAsync(_project, GitOperation.Push, Ct));

        Assert.Equal(_project, ex.Repo);
        Assert.Equal(GitOperation.Push, ex.Operation);
    }

    [Fact]
    public async Task A_github_repository_is_refused_here_and_no_token_is_asked_for()
    {
        var port = new FakePort();
        using var scope = GitLabAgentScope.Use("agent-a");

        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => new GitLabRepoCredentialSource(port).LeaseAsync(new RepoRef("github", "acme/widgets"), GitOperation.Read, Ct));

        Assert.Empty(port.Asked);
    }

    [Fact]
    public async Task The_router_sends_each_forge_to_its_own_source_and_the_rest_to_the_fallback()
    {
        var router = new ForgeRoutingGitCredentialSource(
            new MarkerSource("github-secret"),
            new Dictionary<string, IGitCredentialSource> { ["gitlab"] = new MarkerSource("gitlab-secret") });

        using var gitlab = await router.LeaseAsync(new RepoRef("GitLab", "g/p"), GitOperation.Read, Ct);
        using var github = await router.LeaseAsync(new RepoRef("github", "o/r"), GitOperation.Read, Ct);

        Assert.Equal("gitlab-secret", gitlab.Reveal());
        Assert.Equal("github-secret", github.Reveal());
    }

    [Fact]
    public async Task The_host_registration_wraps_the_bound_source_once_and_gitlab_leases_reach_the_identity_port()
    {
        var port = new FakePort();
        var services = new ServiceCollection();
        services.AddSingleton<IGitCredentialSource>(new MarkerSource("github-secret"));
        services.AddSingleton<IGitLabTokenPort>(port);
        services.AddBazaarGitLabCredentialSource();
        services.AddBazaarGitLabCredentialSource();
        using var provider = services.BuildServiceProvider();

        var source = provider.GetRequiredService<IGitCredentialSource>();
        Assert.IsType<ForgeRoutingGitCredentialSource>(source);
        Assert.Single(services, d => d.ServiceType == typeof(IGitCredentialSource));

        using var github = await source.LeaseAsync(new RepoRef("github", "o/r"), GitOperation.Read, Ct);
        Assert.Equal("github-secret", github.Reveal());
        using var agent = GitLabAgentScope.Use("agent-a");
        using var gitlab = await source.LeaseAsync(_project, GitOperation.Read, Ct);
        Assert.Equal("glpat-agent-a", gitlab.Reveal());
    }

    [Fact]
    public async Task With_nothing_bound_before_it_the_registration_refuses_other_forges_and_a_missing_port_refuses_gitlab()
    {
        var services = new ServiceCollection();
        services.AddBazaarGitLabCredentialSource();
        using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<IGitCredentialSource>();

        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => source.LeaseAsync(new RepoRef("github", "o/r"), GitOperation.Read, Ct));
        using var agent = GitLabAgentScope.Use("agent-a");
        await Assert.ThrowsAsync<GitCredentialUnavailableException>(() => source.LeaseAsync(_project, GitOperation.Read, Ct));
    }
}

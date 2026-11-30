using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Identity.GitHubApp;

public class LeaseGitHubRepositoryScopeTests
{
    private static readonly DateTimeOffset _now = GitHubAppTestSupport.Now;

    private static async Task IssueAsync(InMemoryCredentialLeaseStore store, string agent, string scope, DateTimeOffset expires) =>
        await store.IssueAsync(new LeaseId(Guid.NewGuid()), agent, new CredentialId(Guid.NewGuid()), scope, expires, null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Active_repository_leases_are_the_allowed_names()
    {
        var time = new FakeTimeProvider(_now);
        var store = new InMemoryCredentialLeaseStore(time);
        await IssueAsync(store, "agent-a", "github:repo:Bazaar", _now.AddHours(1));
        await IssueAsync(store, "agent-a", "github:repo:Docs", _now.AddHours(1));
        await IssueAsync(store, "agent-a", "mail:send", _now.AddHours(1));

        var names = await new LeaseGitHubRepositoryScope(store, time).GetAllowedRepositoriesAsync("agent-a", TestContext.Current.CancellationToken);

        Assert.Equal(["Bazaar", "Docs"], names.Order());
    }

    [Fact]
    public async Task Expired_and_other_agents_leases_allow_nothing()
    {
        var time = new FakeTimeProvider(_now);
        var store = new InMemoryCredentialLeaseStore(time);
        await IssueAsync(store, "agent-a", "github:repo:Bazaar", _now.AddMinutes(1));
        await IssueAsync(store, "agent-b", "github:repo:Bazaar", _now.AddHours(1));
        time.Advance(TimeSpan.FromMinutes(2));

        var names = await new LeaseGitHubRepositoryScope(store, time).GetAllowedRepositoriesAsync("agent-a", TestContext.Current.CancellationToken);

        Assert.Empty(names);
    }

    [Fact]
    public async Task A_revoked_lease_allows_nothing()
    {
        var time = new FakeTimeProvider(_now);
        var store = new InMemoryCredentialLeaseStore(time);
        await IssueAsync(store, "agent-a", "github:repo:Bazaar", _now.AddHours(1));
        await store.RevokeAgentAsync("agent-a", TestContext.Current.CancellationToken);

        var names = await new LeaseGitHubRepositoryScope(store, time).GetAllowedRepositoriesAsync("agent-a", TestContext.Current.CancellationToken);

        Assert.Empty(names);
    }

    [Fact]
    public async Task A_minted_token_is_refused_for_a_repository_outside_the_lease()
    {
        var time = new FakeTimeProvider(_now);
        var store = new InMemoryCredentialLeaseStore(time);
        await IssueAsync(store, "agent-a", "github:repo:Bazaar", _now.AddHours(1));
        var keys = new InMemoryGitHubAppKeyStore();
        using var rsa = GitHubAppTestSupport.CreateKey();
        keys.Set("agent-a", new GitHubAppCredentials(555, GitHubAppTestSupport.PemOf(rsa)));
        var client = new GitHubAppTestSupport.FakeInstallationClient(new GitHubInstallationToken("ghs_x", _now.AddHours(1)));
        var minter = new GitHubAppTokenMinter(keys, new GitHubAppJwtSigner(time), client, new LeaseGitHubRepositoryScope(store, time), time);

        await Assert.ThrowsAsync<GitHubAppScopeException>(async () =>
            await minter.MintAsync("agent-a", new GitHubAppTokenRequest(77, ["Other"], GitHubAppTestSupport.Permissions(("contents", "write")), TimeSpan.FromMinutes(10)), TestContext.Current.CancellationToken));
        Assert.Empty(client.Calls);
    }
}

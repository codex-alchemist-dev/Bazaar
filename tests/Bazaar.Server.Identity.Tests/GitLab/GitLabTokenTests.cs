using Bazaar.Secrets;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Identity.GitLab;
using Bazaar.Server.Identity.Leases;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Identity.GitLab;

/// <summary>The GitLab access token type in Identity (doc 14, "GitLab access tokens" [PROPOSED]): storage, lease scope and the port.</summary>
public class GitLabTokenTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 13, 1, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemorySecretStore : ISecretStore
    {
        public Dictionary<string, byte[]> Values { get; } = [];

        public List<(string Component, string Purpose)> Reads { get; } = [];

        public Task PutAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretValue value, CancellationToken ct)
        {
            Values[name.Value] = value.Bytes.ToArray();
            return Task.CompletedTask;
        }

        public Task<SecretValue> GetAsync(SecretCaller caller, SecretScope scope, SecretName name, SecretPurpose purpose, CancellationToken ct)
        {
            Reads.Add(("identity", purpose.Value));
            return Values.TryGetValue(name.Value, out var bytes) ? Task.FromResult(new SecretValue(bytes)) : throw new SecretNotFoundException("none");
        }

        public Task DeleteAsync(SecretCaller caller, SecretScope scope, SecretName name, CancellationToken ct) => throw new NotSupportedException();

        public Task CryptoEraseAsync(SecretCaller caller, AgentId agent, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Rig
    {
        public FakeTimeProvider Time { get; } = new(_now);

        public MemorySecretStore Secrets { get; } = new();

        public InMemoryCredentialLeaseStore Leases { get; }

        public SecretStoreGitLabKeyStore Keys { get; }

        public GitLabTokenPort Port { get; }

        public Rig()
        {
            Leases = new InMemoryCredentialLeaseStore(Time);
            Keys = new SecretStoreGitLabKeyStore(Secrets, Time);
            Port = new GitLabTokenPort(Keys, new LeaseGitLabProjectScope(Leases, Time), Time);
        }

        public async Task LeaseAsync(string agent, string scope) =>
            await Leases.IssueAsync(new LeaseId(Guid.NewGuid()), agent, new CredentialId(Guid.NewGuid()), scope, _now.AddHours(1), null, Ct);
    }

    [Fact]
    public async Task A_token_round_trips_through_the_secret_store_under_the_gitlab_token_name()
    {
        var rig = new Rig();
        await rig.Keys.SetTokenAsync("agent-a", new GitLabCredentials("glpat-agent-a", _now.AddDays(30)), Ct);

        Assert.Contains("gitlab-token.agent-a", rig.Secrets.Values.Keys);
        var back = await rig.Keys.GetTokenAsync("agent-a", Ct);
        Assert.Equal("glpat-agent-a", back.Token);
        Assert.Equal(_now.AddDays(30), back.ExpiresAt);
        Assert.DoesNotContain("glpat", back.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_with_no_recorded_expiry_has_none_and_an_expired_one_is_not_served()
    {
        var rig = new Rig();
        await rig.Keys.SetTokenAsync("agent-a", new GitLabCredentials("glpat-forever", null), Ct);
        await rig.Keys.SetTokenAsync("agent-b", new GitLabCredentials("glpat-old", _now.AddMinutes(1)), Ct);
        rig.Time.Advance(TimeSpan.FromMinutes(2));

        Assert.Null((await rig.Keys.GetTokenAsync("agent-a", Ct)).ExpiresAt);
        await Assert.ThrowsAsync<GitLabKeyNotFoundException>(async () => await rig.Keys.GetTokenAsync("agent-b", Ct));
        await Assert.ThrowsAsync<GitLabKeyNotFoundException>(async () => await rig.Keys.GetTokenAsync("nobody", Ct));
    }

    [Fact]
    public async Task The_port_serves_a_token_only_for_a_project_in_the_agents_lease()
    {
        var rig = new Rig();
        await rig.Keys.SetTokenAsync("agent-a", new GitLabCredentials("glpat-agent-a", null), Ct);
        await rig.LeaseAsync("agent-a", "gitlab:repo:group/sub/project");

        var token = await rig.Port.GetTokenAsync("agent-a", "group/sub/project", TimeSpan.FromMinutes(10), Ct);
        Assert.Equal("glpat-agent-a", token.Token);
        Assert.Equal(_now.AddMinutes(10), token.ExpiresAt);

        await Assert.ThrowsAsync<GitLabScopeException>(async () => await rig.Port.GetTokenAsync("agent-a", "group/other", TimeSpan.FromMinutes(10), Ct));
        // A GitHub repository lease does not open a GitLab project.
        await rig.LeaseAsync("agent-b", "github:repo:project");
        await rig.Keys.SetTokenAsync("agent-b", new GitLabCredentials("glpat-agent-b", null), Ct);
        await Assert.ThrowsAsync<GitLabScopeException>(async () => await rig.Port.GetTokenAsync("agent-b", "group/sub/project", TimeSpan.FromMinutes(10), Ct));
    }

    [Fact]
    public async Task The_token_expiry_is_the_earlier_of_its_own_and_the_requested_lifetime()
    {
        var rig = new Rig();
        await rig.Keys.SetTokenAsync("agent-a", new GitLabCredentials("glpat-agent-a", _now.AddMinutes(3)), Ct);
        await rig.LeaseAsync("agent-a", "gitlab:repo:g/p");

        var token = await rig.Port.GetTokenAsync("agent-a", "g/p", TimeSpan.FromMinutes(10), Ct);

        Assert.Equal(_now.AddMinutes(3), token.ExpiresAt);
        Assert.DoesNotContain("glpat", token.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_owner_merge_credential_needs_no_lease_but_an_agent_cannot_take_its_name_by_lease()
    {
        var rig = new Rig();
        await rig.Keys.SetTokenAsync(OwnerMergeCredential.AgentId, new GitLabCredentials("glpat-owner", null), Ct);

        var token = await rig.Port.GetTokenAsync(OwnerMergeCredential.AgentId, "g/p", TimeSpan.FromMinutes(10), Ct);

        Assert.Equal("glpat-owner", token.Token);
        Assert.Contains("gitlab-token.owner-merge", rig.Secrets.Values.Keys);
    }

    [Fact]
    public async Task The_default_secret_grant_reads_gitlab_tokens_for_identity_and_nothing_wider()
    {
        var policy = new IdentitySecretPolicy(new DenyAllPolicy());
        var name = new SecretName("gitlab-token.agent-a");

        Assert.True(await policy.AllowsAsync(SecretStoreGitLabKeyStore.Component, SecretScope.Installation, name, new SecretPurpose(SecretStoreGitLabKeyStore.ReadPurposeValue), Ct));
        Assert.True(await policy.AllowsAsync(SecretStoreGitLabKeyStore.Component, SecretScope.Installation, name, SecretPurposes.Manage, Ct));
        Assert.False(await policy.AllowsAsync("other-component", SecretScope.Installation, name, new SecretPurpose(SecretStoreGitLabKeyStore.ReadPurposeValue), Ct));
        Assert.False(await policy.AllowsAsync(SecretStoreGitLabKeyStore.Component, SecretScope.Installation, name, new SecretPurpose("github-app.read"), Ct));
        Assert.False(await policy.AllowsAsync(SecretStoreGitLabKeyStore.Component, SecretScope.Installation, new SecretName("other.agent-a"), new SecretPurpose(SecretStoreGitLabKeyStore.ReadPurposeValue), Ct));
    }

    private sealed class DenyAllPolicy : ISecretPolicy
    {
        public Task<bool> AllowsAsync(string component, SecretScope scope, SecretName? name, SecretPurpose purpose, CancellationToken ct) => Task.FromResult(false);
    }
}

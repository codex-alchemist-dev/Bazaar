using Bazaar.Server.GitHub.Ingress;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.GitHub.Tests.Ingress;

/// <summary>The verifier principal's clone credential (PROPOSED, doc 17): read-only, one repository, fail closed.</summary>
public sealed class GitHubVerificationCloneAuthTests
{
    private static GitHubVerificationOptions Verifier => new() { VerifierPrincipalId = "verifier-principal" };

    private static GitHubIngressOptions Installed => new() { InstallationId = 77 };

    [Fact]
    public async Task The_clone_credential_follows_the_configured_web_address()
    {
        var auth = new GitHubVerificationCloneAuth(new FakePort(), Verifier, Installed, new Uri("https://ghe.example.org/"));

        var result = await auth.AcquireAsync("codex-alchemist-dev/Bazaar", TestContext.Current.CancellationToken);

        Assert.Equal("https://ghe.example.org/", result.Credential!.UrlPrefix);
    }

    [Fact]
    public async Task Mints_a_contents_read_token_for_the_one_repository_as_the_verifier_principal()
    {
        var port = new FakePort();
        var auth = new GitHubVerificationCloneAuth(port, Verifier, Installed);

        var result = await auth.AcquireAsync("codex-alchemist-dev/Bazaar", TestContext.Current.CancellationToken);

        Assert.True(result.IsAvailable);
        Assert.Equal("https://github.com/", result.Credential!.UrlPrefix);
        Assert.Equal("x-access-token", result.Credential.Username);
        Assert.Equal("tok", result.Credential.Token);
        var call = Assert.Single(port.Calls);
        Assert.Equal("verifier-principal", call.AgentId);
        Assert.Equal(77, call.InstallationId);
        Assert.Equal(["Bazaar"], call.Repositories);
        Assert.Equal(new Dictionary<string, string> { ["contents"] = "read" }, call.Permissions);
    }

    [Fact]
    public async Task No_token_port_is_unavailable()
    {
        var result = await new GitHubVerificationCloneAuth(null, Verifier, Installed).AcquireAsync("o/r", TestContext.Current.CancellationToken);

        Assert.False(result.IsAvailable);
        Assert.NotNull(result.UnavailableReason);
    }

    [Fact]
    public async Task No_verifier_principal_is_unavailable_and_mints_nothing()
    {
        var port = new FakePort();

        var result = await new GitHubVerificationCloneAuth(port, new GitHubVerificationOptions(), Installed).AcquireAsync("o/r", TestContext.Current.CancellationToken);

        Assert.False(result.IsAvailable);
        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task No_installation_id_is_unavailable_and_mints_nothing()
    {
        var port = new FakePort();

        var result = await new GitHubVerificationCloneAuth(port, Verifier, new GitHubIngressOptions()).AcquireAsync("o/r", TestContext.Current.CancellationToken);

        Assert.False(result.IsAvailable);
        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task A_refused_mint_is_unavailable_and_the_reason_carries_no_detail()
    {
        var port = new FakePort { Throw = new InvalidOperationException("agent verifier-principal has no lease for repo Secret-Name") };

        var result = await new GitHubVerificationCloneAuth(port, Verifier, Installed).AcquireAsync("o/r", TestContext.Current.CancellationToken);

        Assert.False(result.IsAvailable);
        Assert.DoesNotContain("Secret-Name", result.UnavailableReason, StringComparison.Ordinal);
    }

    private sealed class FakePort : IGitHubAppTokenPort
    {
        public List<(string AgentId, long InstallationId, IReadOnlyList<string> Repositories, IReadOnlyDictionary<string, string> Permissions)> Calls { get; } = [];

        public Exception? Throw { get; init; }

        public ValueTask<IdentityInstallationToken> MintInstallationTokenAsync(
            string agentId, long installationId, IReadOnlyList<string> repositoryNames, IReadOnlyDictionary<string, string> permissions, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Calls.Add((agentId, installationId, repositoryNames, permissions));
            return ValueTask.FromResult(new IdentityInstallationToken("tok", DateTimeOffset.UnixEpoch));
        }
    }
}

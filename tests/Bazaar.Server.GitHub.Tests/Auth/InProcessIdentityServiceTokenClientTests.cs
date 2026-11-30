using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.Identity.GitHubApp;

namespace Bazaar.Server.GitHub.Tests.Auth;

public sealed class InProcessIdentityServiceTokenClientTests
{
    private sealed class RecordingPort(Func<IdentityInstallationToken> result) : IGitHubAppTokenPort
    {
        public List<(string Agent, long Installation, IReadOnlyList<string> Names)> Calls { get; } = [];

        public ValueTask<IdentityInstallationToken> MintInstallationTokenAsync(
            string agentId, long installationId, IReadOnlyList<string> repositoryNames,
            IReadOnlyDictionary<string, string> permissions, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            Calls.Add((agentId, installationId, repositoryNames));
            return ValueTask.FromResult(result());
        }
    }

    private static readonly IReadOnlyDictionary<string, string> _contents = new Dictionary<string, string> { ["contents"] = "write" };

    [Fact]
    public async Task A_scoped_request_returns_the_minted_token()
    {
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        var port = new RecordingPort(() => new IdentityInstallationToken("ghs_ok", expires));
        var client = new InProcessIdentityServiceTokenClient(port);

        var response = await client.ExchangeAsync(new GitHubTokenScope(77, [1], _contents, "agent-a", ["Bazaar"]), CancellationToken.None);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("ghs_ok", response.Token);
        Assert.Equal(expires, response.ExpiresAt);
        var call = Assert.Single(port.Calls);
        Assert.Equal("agent-a", call.Agent);
        Assert.Equal(77, call.Installation);
        Assert.Equal(["Bazaar"], call.Names);
    }

    [Fact]
    public async Task A_scope_without_an_agent_is_refused_before_any_mint()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not run"));
        var client = new InProcessIdentityServiceTokenClient(port);

        var response = await client.ExchangeAsync(new GitHubTokenScope(77, [1], _contents, null, ["Bazaar"]), CancellationToken.None);

        Assert.Equal(403, response.StatusCode);
        Assert.Equal("no_agent", response.ErrorCode);
        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task A_scope_without_repository_names_is_refused_before_any_mint()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not run"));
        var client = new InProcessIdentityServiceTokenClient(port);

        var response = await client.ExchangeAsync(new GitHubTokenScope(77, [], _contents, "agent-a"), CancellationToken.None);

        Assert.Equal("no_repository", response.ErrorCode);
        Assert.Empty(port.Calls);
    }

    [Fact]
    public async Task A_refused_mint_returns_a_code_and_no_message()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("agent-a secret detail"));
        var client = new InProcessIdentityServiceTokenClient(port);

        var response = await client.ExchangeAsync(new GitHubTokenScope(77, [1], _contents, "agent-a", ["Bazaar"]), CancellationToken.None);

        Assert.Equal("mint_refused", response.ErrorCode);
        Assert.Null(response.Token);
        Assert.DoesNotContain("secret", response.ToString());
    }
}

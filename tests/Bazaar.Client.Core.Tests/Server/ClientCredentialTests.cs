using Bazaar.Client.Abstractions.Server;

namespace Bazaar.Client.Core.Tests.Server;

[Collection("ClientCredential")]
public sealed class ClientCredentialTests : IDisposable
{
    public ClientCredentialTests() => ClientCredential.Clear();

    public void Dispose() => ClientCredential.Clear();

    [Fact]
    public void An_endpoint_built_before_sign_in_sends_the_token_that_arrives_later()
    {
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:8080/"));
        Assert.Null(endpoint.Credential);

        var token = "token-1";
        ClientCredential.Use(() => token);
        Assert.Equal("token-1", endpoint.Credential);

        token = "token-2";
        Assert.Equal("token-2", endpoint.Credential);
    }

    [Fact]
    public void An_explicit_credential_wins_over_the_session_token()
    {
        ClientCredential.Use(() => "session");
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:8080/"), "explicit");
        Assert.Equal("explicit", endpoint.Credential);
        Assert.Equal("session", (endpoint with { Credential = null }).Credential);
    }
}

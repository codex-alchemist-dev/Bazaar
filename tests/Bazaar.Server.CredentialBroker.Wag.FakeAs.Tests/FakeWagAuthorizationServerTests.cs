using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Server.CredentialBroker.Wag.FakeAs;

namespace Bazaar.Server.CredentialBroker.Wag.FakeAs.Tests;

public sealed class FakeWagAuthorizationServerTests
{
    [Fact]
    public async Task HappyPath_IssuesOpaqueTokenBoundToResource_WithoutRefreshToken()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        string assertion = idp.Assertion("agent/alpha", WagTokenRequest.AsIssuer, lifetimeSeconds: 60, scope: "repo:read");

        TokenReply reply = await WagTokenRequest.PostAsync(http, assertion, scope: "repo:read");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        string? accessToken = reply.Text("access_token");
        Assert.False(string.IsNullOrEmpty(accessToken));
        Assert.Equal("Bearer", reply.Text("token_type"));
        Assert.Equal("repo:read", reply.Text("scope"));
        Assert.False(reply.Has("refresh_token"));

        JsonElement expiresIn = reply.Body["expires_in"];
        Assert.True(expiresIn.GetInt32() <= 60 + 5, "token must not outlive the assertion by more than a few seconds");

        Assert.Equal(1, server.TokensIssued);
        FakeWagIssuedToken issued = Assert.Single(server.IssuedTokens);
        Assert.Equal(accessToken, issued.AccessToken);
        Assert.Equal(WagTokenRequest.ResourceUri, issued.Audience);
        Assert.Equal(WagIdp.IssuerId, issued.Issuer);
        Assert.Equal("agent/alpha", issued.Subject);
    }

    [Fact]
    public async Task WrongTyp_IsRejected()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        long now = WagIdp.Now;
        var header = WagIdp.Header();
        header["typ"] = "JWT";
        string assertion = idp.Sign(header, WagIdp.Claims("agent/alpha", WagTokenRequest.AsIssuer, now, now + 60));

        TokenReply reply = await WagTokenRequest.PostAsync(http, assertion);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("invalid_grant", reply.Text("error"));
        Assert.Contains("oauth-wag+jwt", reply.Text("error_description"));
        Assert.Equal(0, server.TokensIssued);
        Assert.Empty(server.SeenAgents);
    }

    [Fact]
    public async Task BadSignature_IsRejected()
    {
        using var idp = new WagIdp();
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        long now = WagIdp.Now;
        string assertion = idp.Sign(
            WagIdp.Header(),
            WagIdp.Claims("agent/alpha", WagTokenRequest.AsIssuer, now, now + 60),
            signingKey: attacker);

        TokenReply reply = await WagTokenRequest.PostAsync(http, assertion);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("invalid_grant", reply.Text("error"));
        Assert.Contains("signature", reply.Text("error_description"));
        Assert.Equal(0, server.TokensIssued);
        Assert.Empty(server.SeenAgents);
    }

    [Fact]
    public async Task WrongAudience_IsRejected_IncludingArrayForm()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        long now = WagIdp.Now;

        TokenReply other = await WagTokenRequest.PostAsync(
            http,
            idp.Assertion("agent/alpha", "https://someone-else.example"));
        Assert.Equal("invalid_grant", other.Text("error"));
        Assert.Contains("aud", other.Text("error_description"));

        var arrayAudience = WagIdp.Claims("agent/alpha", WagTokenRequest.AsIssuer, now, now + 60);
        arrayAudience["aud"] = new[] { WagTokenRequest.AsIssuer };
        TokenReply array = await WagTokenRequest.PostAsync(http, idp.Sign(WagIdp.Header(), arrayAudience));
        Assert.Equal(HttpStatusCode.BadRequest, array.Status);
        Assert.Equal("invalid_grant", array.Text("error"));

        Assert.Equal(0, server.TokensIssued);
    }

    [Fact]
    public async Task TokenEndpointUrl_IsAcceptedAsAudience()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        TokenReply reply = await WagTokenRequest.PostAsync(
            http,
            idp.Assertion("agent/alpha", server.TokenEndpoint.AbsoluteUri));

        Assert.Equal(HttpStatusCode.OK, reply.Status);
    }

    [Fact]
    public async Task Expired_IsRejected()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        long now = WagIdp.Now;
        string assertion = idp.Sign(
            WagIdp.Header(),
            WagIdp.Claims("agent/alpha", WagTokenRequest.AsIssuer, now - 120, now - 30));

        TokenReply reply = await WagTokenRequest.PostAsync(http, assertion);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("invalid_grant", reply.Text("error"));
        Assert.Contains("expired", reply.Text("error_description"));
        Assert.Equal(0, server.TokensIssued);
    }

    [Fact]
    public async Task ReplayedJti_IsRejected_WhenSwitchedOn()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        string assertion = idp.Assertion("agent/alpha", WagTokenRequest.AsIssuer);

        TokenReply first = await WagTokenRequest.PostAsync(http, assertion);
        TokenReply second = await WagTokenRequest.PostAsync(http, assertion);

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.BadRequest, second.Status);
        Assert.Equal("invalid_grant", second.Text("error"));
        Assert.Contains("jti", second.Text("error_description"));
        Assert.Equal(1, server.TokensIssued);
    }

    [Fact]
    public async Task ReplayedJti_IsAccepted_WhenSwitchedOff()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(
            WagTokenRequest.Policy(idp, rejectReplayedJti: false));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        string assertion = idp.Assertion("agent/alpha", WagTokenRequest.AsIssuer);

        TokenReply first = await WagTokenRequest.PostAsync(http, assertion);
        TokenReply second = await WagTokenRequest.PostAsync(http, assertion);

        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(2, server.TokensIssued);
    }

    [Fact]
    public async Task UnseenSubject_IsAcceptedOnFirstUse_AndRecordedAsIssuerSubjectPair()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        Assert.Empty(server.SeenAgents);

        TokenReply reply = await WagTokenRequest.PostAsync(
            http,
            idp.Assertion("agent/never-seen-before", WagTokenRequest.AsIssuer));

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var seen = Assert.Single(server.SeenAgents);
        Assert.Equal((WagIdp.IssuerId, "agent/never-seen-before"), seen);
    }

    [Fact]
    public async Task ScopeRequest_IsGrantedOnlyItsAllowedSubset()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        TokenReply reply = await WagTokenRequest.PostAsync(
            http,
            idp.Assertion("agent/alpha", WagTokenRequest.AsIssuer),
            scope: "issues:write admin:everything");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal("issues:write", reply.Text("scope"));
        Assert.Equal("issues:write", Assert.Single(server.IssuedTokens).Scope);
    }

    [Fact]
    public async Task ScopeRequest_WithNothingAllowed_IsInvalidScope()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        TokenReply reply = await WagTokenRequest.PostAsync(
            http,
            idp.Assertion("agent/alpha", WagTokenRequest.AsIssuer),
            scope: "admin:everything");

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("invalid_scope", reply.Text("error"));
        Assert.Equal(0, server.TokensIssued);
    }

    [Fact]
    public async Task HeaderKeyMaterial_IsIgnored()
    {
        using var idp = new WagIdp();
        using var attacker = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        long now = WagIdp.Now;

        // The attacker embeds its own public key and points jku, x5u and x5c at material it controls, then signs with its key.
        var header = WagIdp.Header();
        header["jwk"] = attacker.PublicJwk();
        header["jku"] = "https://attacker.example/keys.json";
        header["x5u"] = "https://attacker.example/cert.pem";
        header["x5c"] = new[] { "AAAA" };
        header["kid"] = WagIdp.Kid;
        string forged = idp.Sign(
            header,
            WagIdp.Claims("agent/alpha", WagTokenRequest.AsIssuer, now, now + 60),
            signingKey: attacker.Key);

        TokenReply reply = await WagTokenRequest.PostAsync(http, forged);

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal("invalid_grant", reply.Text("error"));
        Assert.Equal(0, server.TokensIssued);
        Assert.Empty(server.SeenAgents);
    }

    [Fact]
    public async Task UnregisteredIssuer_IsRejected_NamingTheAdministrator()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(
            new FakeWagAsOptions { Issuer = WagTokenRequest.AsIssuer, AcceptedResources = [WagTokenRequest.ResourceUri] });
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        TokenReply reply = await WagTokenRequest.PostAsync(http, idp.Assertion("agent/alpha", WagTokenRequest.AsIssuer));

        Assert.Equal("invalid_grant", reply.Text("error"));
        Assert.Contains("administrator", reply.Text("error_description"));
    }

    [Fact]
    public async Task ResourceProblems_AreInvalidTarget()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        TokenReply missing = await WagTokenRequest.PostAsync(http, idp.Assertion("agent/a", WagTokenRequest.AsIssuer), resource: null);
        TokenReply notServed = await WagTokenRequest.PostAsync(http, idp.Assertion("agent/b", WagTokenRequest.AsIssuer), resource: "https://elsewhere.example/api");

        Assert.Equal("invalid_target", missing.Text("error"));
        Assert.Equal("invalid_target", notServed.Text("error"));
        Assert.Equal(0, server.TokensIssued);
    }

    [Fact]
    public async Task Metadata_AdvertisesWagProfileAndJwtBearerGrant()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        using HttpResponseMessage response = await http.GetAsync("/.well-known/oauth-authorization-server");
        string json = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WagTokenRequest.AsIssuer, root.GetProperty("issuer").GetString());
        Assert.Contains(
            "urn:ietf:params:oauth:grant-profile:wag",
            root.GetProperty("authorization_grant_profiles_supported").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains(
            "urn:ietf:params:oauth:grant-type:jwt-bearer",
            root.GetProperty("grant_types_supported").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Listener_IsLoopbackOnly()
    {
        using var idp = new WagIdp();
        await using var server = await FakeWagAuthorizationServer.StartAsync(WagTokenRequest.Policy(idp));

        Assert.Equal("127.0.0.1", server.BaseAddress.Host);
        Assert.True(IPAddress.IsLoopback(IPAddress.Parse(server.BaseAddress.Host)));
        Assert.NotEqual(0, server.BaseAddress.Port);
    }
}

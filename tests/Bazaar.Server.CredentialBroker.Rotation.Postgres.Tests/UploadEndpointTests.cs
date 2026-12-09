using System.Net;
using System.Text;
using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres.Tests;

/// <summary>The owner-only upload route (doc 48 section 10): who may call it, what it refuses, and that the key never comes back.</summary>
public sealed class UploadEndpointTests : IAsyncLifetime
{
    private readonly SecretWorld _secrets = new();
    private readonly MemoryCandidateLog _log = new();
    private readonly CapturingAudit _audit = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The bearer text picks the principal kind, like the host's authenticator would resolve it.
    private sealed class FakeAuthenticator : IHttpCallerAuthenticator
    {
        public Task<(PrincipalRef? Principal, IResult? Failure)> AuthenticateAsync(HttpContext http)
        {
            var header = http.Request.Headers.Authorization.ToString();
            var kind = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : null;
            return Task.FromResult<(PrincipalRef?, IResult?)>(kind is null
                ? (null, Results.Text("{\"error\":\"unauthenticated\"}", "application/json", statusCode: 401))
                : (new PrincipalRef(Guid.NewGuid(), kind), null));
        }
    }

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<IHttpCallerAuthenticator, FakeAuthenticator>();
        var issuer = new ManualGitHubAppKeyIssuer(_secrets.Store, _log, _audit, TimeProvider.System);
        builder.Services.AddSingleton<IGitHubAppKeyUploads>(issuer);
        builder.Services.AddSingleton<IModuleEndpoints, GitHubAppKeyUploadEndpoints>();
        _app = builder.Build();
        _app.MapBazaarModuleEndpoints();
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
        await _secrets.SetAppAsync("agent-1", 7, SecretWorld.Pem());
        await _log.RecordAsync("github-app-key", "upload:agent-1", RotationCandidateState.Staged, ManualGitHubAppKeyIssuer.WaitingDetail, Ct);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private static HttpRequestMessage Upload(string? bearer, string body, string agent = "agent-1")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/broker/v1/rotation/github-app-key/" + agent)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (bearer is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        }

        return request;
    }

    private static string Body(string pem) => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["privateKeyPem"] = pem });

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    [InlineData("device")]
    public async Task A_non_owner_cannot_upload_and_nothing_is_stored(string kind)
    {
        var response = await _client.SendAsync(Upload(kind, Body(SecretWorld.Pem())), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(await _secrets.HasCandidateAsync("agent-1"));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task An_unauthenticated_caller_gets_401_and_nothing_is_stored()
    {
        var response = await _client.SendAsync(Upload(null, Body(SecretWorld.Pem())), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(await _secrets.HasCandidateAsync("agent-1"));
    }

    [Fact]
    public async Task A_non_owner_cannot_list_the_pending_uploads()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/broker/v1/rotation/github-app-key/pending");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "human");

        Assert.Equal(HttpStatusCode.Forbidden, (await _client.SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_owner_uploads_a_valid_key_and_the_answer_never_echoes_it()
    {
        var pem = SecretWorld.Pem();

        var response = await _client.SendAsync(Upload("owner", Body(pem)), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("PRIVATE KEY", text, StringComparison.Ordinal);
        Assert.True(await _secrets.HasCandidateAsync("agent-1"));
        Assert.DoesNotContain("PRIVATE KEY", Assert.Single(_audit.Entries).Payload, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"privateKeyPem\":\"nope\"}", HttpStatusCode.BadRequest, "invalid_key")]
    [InlineData("{\"other\":1}", HttpStatusCode.BadRequest, "invalid_key")]
    [InlineData("not json", HttpStatusCode.BadRequest, "invalid_key")]
    [InlineData("[]", HttpStatusCode.BadRequest, "invalid_key")]
    public async Task The_owner_gets_a_refusal_for_an_invalid_key_and_nothing_is_stored(string body, HttpStatusCode status, string code)
    {
        var response = await _client.SendAsync(Upload("owner", body), Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.Contains(code, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.False(await _secrets.HasCandidateAsync("agent-1"));
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task An_agent_with_no_pending_rotation_is_404_and_an_oversized_body_is_413()
    {
        var none = await _client.SendAsync(Upload("owner", Body(SecretWorld.Pem()), agent: "agent-2"), Ct);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);

        var big = await _client.SendAsync(Upload("owner", Body(new string('x', 40_000))), Ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.False(await _secrets.HasCandidateAsync("agent-1"));
    }

    [Fact]
    public async Task The_owner_lists_the_agents_that_wait_for_a_key()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/broker/v1/rotation/github-app-key/pending");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "owner");

        var response = await _client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("agent-1", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_upload_service_the_route_answers_503()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<IHttpCallerAuthenticator, FakeAuthenticator>();
        builder.Services.AddSingleton<IModuleEndpoints, GitHubAppKeyUploadEndpoints>();
        await using var app = builder.Build();
        app.MapBazaarModuleEndpoints();
        await app.StartAsync(Ct);

        var response = await app.GetTestClient().SendAsync(Upload("owner", Body(SecretWorld.Pem())), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}

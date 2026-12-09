using System.Net;
using System.Text;

namespace Bazaar.Server.CredentialBroker.Wag.Tests;

public sealed class WagTokenClientTests
{
    private sealed class Stub(HttpStatusCode status, string body, Exception? throws = null) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Form { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Form = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return throws is not null
                ? throw throws
                : new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Uri _endpoint = new("https://as.example.test/token");

    private static async Task<(WagTokenResult Result, Stub Handler)> Run(HttpStatusCode status, string body, Exception? throws = null, string? resource = "https://api.example.test/")
    {
        var stub = new Stub(status, body, throws);
        using var http = new HttpClient(stub);
        return (await new WagTokenClient(http).RequestTokenAsync(new WagTokenRequest(_endpoint, "a.b.c", resource), Ct), stub);
    }

    [Fact]
    public async Task Sends_the_rfc7523_form_and_parses_the_token()
    {
        var (r, stub) = await Run(HttpStatusCode.OK, """{"access_token":"tok","token_type":"Bearer","expires_in":300,"refresh_token":"nope"}""");
        Assert.True(r.Ok);
        Assert.Equal("tok", r.AccessToken);
        Assert.Equal(300, r.ExpiresInSeconds);
        Assert.Equal("Bearer", r.TokenType);
        Assert.Equal(HttpMethod.Post, stub.Request!.Method);
        Assert.Equal(_endpoint, stub.Request.RequestUri);
        var fields = WebUtility.UrlDecode(stub.Form!).Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", fields["grant_type"]);
        Assert.Equal("a.b.c", fields["assertion"]);
        Assert.Equal("https://api.example.test/", fields["resource"]);
        Assert.Null(stub.Request.Headers.Authorization);
    }

    [Fact]
    public async Task Resource_is_omitted_when_none_and_expires_in_is_optional()
    {
        var (r, stub) = await Run(HttpStatusCode.OK, """{"access_token":"tok"}""", resource: null);
        Assert.True(r.Ok);
        Assert.Null(r.ExpiresInSeconds);
        Assert.DoesNotContain("resource", stub.Form!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Oauth_errors_map_with_description_and_uri()
    {
        var (r, _) = await Run(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"unknown issuer","error_uri":"https://as.example.test/help"}""");
        Assert.False(r.Ok);
        Assert.Equal(WagTokenFailure.OAuthError, r.Failure);
        Assert.Equal("invalid_grant", r.Error);
        Assert.Equal("unknown issuer", r.ErrorDescription);
        Assert.Equal("https://as.example.test/help", r.ErrorUri);
        Assert.Equal(400, r.HttpStatus);
    }

    [Fact]
    public async Task A_long_error_description_is_cut()
    {
        var (r, _) = await Run(HttpStatusCode.BadRequest, $$"""{"error":"invalid_grant","error_description":"{{new string('x', 5000)}}"}""");
        Assert.Equal(512, r.ErrorDescription!.Length);
    }

    [Theory]
    [InlineData("""{"token_type":"Bearer"}""")]
    [InlineData("""{"access_token":""}""")]
    [InlineData("""{"access_token":5}""")]
    [InlineData("not json")]
    [InlineData("[1]")]
    public async Task A_success_without_an_access_token_is_refused(string body)
    {
        var (r, _) = await Run(HttpStatusCode.OK, body);
        Assert.False(r.Ok);
        Assert.Equal(WagTokenFailure.MalformedResponse, r.Failure);
    }

    [Fact]
    public async Task A_failure_status_without_an_oauth_error_is_malformed_even_with_a_token_field()
    {
        var (r, _) = await Run(HttpStatusCode.InternalServerError, """{"access_token":"tok"}""");
        Assert.False(r.Ok);
        Assert.Equal(WagTokenFailure.MalformedResponse, r.Failure);
    }

    [Fact]
    public async Task Transport_failures_are_typed()
    {
        var (r, _) = await Run(HttpStatusCode.OK, "", new HttpRequestException("down"));
        Assert.Equal(WagTokenFailure.Transport, r.Failure);
    }

    [Fact]
    public async Task Non_https_endpoint_and_empty_assertion_are_refused_without_sending()
    {
        var stub = new Stub(HttpStatusCode.OK, """{"access_token":"t"}""");
        using var http = new HttpClient(stub);
        var client = new WagTokenClient(http);
        Assert.Equal(WagTokenFailure.InvalidRequest, (await client.RequestTokenAsync(new WagTokenRequest(new Uri("http://as.example.test/t"), "a.b.c"), Ct)).Failure);
        Assert.Equal(WagTokenFailure.InvalidRequest, (await client.RequestTokenAsync(new WagTokenRequest(_endpoint, " "), Ct)).Failure);
        Assert.Null(stub.Request);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/t", true, true)]
    [InlineData("http://[::1]:8080/t", true, true)]
    [InlineData("http://127.0.0.1:8080/t", false, false)]
    [InlineData("http://localhost:8080/t", true, false)]
    [InlineData("http://10.0.0.5/t", true, false)]
    [InlineData("http://as.example.test/t", true, false)]
    [InlineData("https://as.example.test/t", false, true)]
    public async Task Plain_http_is_allowed_only_to_a_loopback_address_and_only_when_the_option_is_on(string endpoint, bool allowLoopback, bool expectedSent)
    {
        var stub = new Stub(HttpStatusCode.OK, """{"access_token":"tok"}""");
        using var http = new HttpClient(stub);

        var r = await new WagTokenClient(http, allowLoopback).RequestTokenAsync(new WagTokenRequest(new Uri(endpoint), "a.b.c"), Ct);

        Assert.Equal(expectedSent, stub.Request is not null);
        Assert.Equal(expectedSent, r.Ok);
        if (!expectedSent)
        {
            Assert.Equal(WagTokenFailure.InvalidRequest, r.Failure);
        }
    }
}

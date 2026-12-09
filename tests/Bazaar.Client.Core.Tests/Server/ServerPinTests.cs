using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bazaar.Client.Abstractions.Server;
using Bazaar.CompanyIdentity;

namespace Bazaar.Client.Core.Tests.Server;

public sealed class ServerPinTests
{
    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=company-server", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static string OtherPin() => new string('a', 64);

    [Fact]
    public void Compute_is_64_lowercase_hex_and_matches_the_certificate()
    {
        using var cert = SelfSigned();
        var pin = ServerPin.Compute(cert);

        Assert.True(ServerPin.IsWellFormed(pin));
        Assert.True(ServerPin.Matches(cert, pin));
        Assert.False(ServerPin.Matches(cert, OtherPin()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABCDEF")]
    [InlineData("A0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("g000000000000000000000000000000000000000000000000000000000000000")]
    public void IsWellFormed_rejects_anything_that_is_not_a_64_char_lowercase_hex_pin(string? pin)
    {
        Assert.False(ServerPin.IsWellFormed(pin));
    }

    [Fact]
    public void Pinned_handler_accepts_only_the_pinned_key_and_ignores_chain_errors()
    {
        using var pinned = SelfSigned();
        using var other = SelfSigned();
        var pin = ServerPin.Compute(pinned);

        using var handler = ServerPin.CreatePinnedHandler(pin);
        var callback = handler.SslOptions.RemoteCertificateValidationCallback!;

        Assert.True(callback(this, pinned, null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(callback(this, other, null, SslPolicyErrors.None));
        Assert.False(callback(this, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));
    }

    [Fact]
    public void Pinned_handler_refuses_a_malformed_pin()
    {
        Assert.Throws<ArgumentException>(() => ServerPin.CreatePinnedHandler("not-a-pin"));
    }

    [Fact]
    public async Task Https_endpoint_without_a_pin_refuses_every_request()
    {
        var endpoint = new ServerEndpoint(new Uri("https://company.example/"));

        Assert.NotNull(endpoint.RefusalReason());
        using var http = endpoint.CreateHttpClient(endpoint.CreateHandler());
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("/", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Https_endpoint_with_a_pin_gets_a_handler()
    {
        var endpoint = new ServerEndpoint(new Uri("https://company.example/"), KeyHashPin: OtherPin());

        using var handler = endpoint.CreateHandler();
        Assert.IsType<SocketsHttpHandler>(handler);
    }

    [Fact]
    public async Task Plain_http_off_loopback_refuses_every_request()
    {
        var endpoint = new ServerEndpoint(new Uri("http://company.example/"), KeyHashPin: OtherPin());

        Assert.NotNull(endpoint.RefusalReason());
        using var http = endpoint.CreateHttpClient(endpoint.CreateHandler());
        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("/", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_client_over_a_supplied_handler_keeps_its_own_breaker_state()
    {
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:18080/"));

        // Failures through one fake upstream must neither open the breaker for the next client nor for the real server's clients.
        for (var round = 0; round < 3; round++)
        {
            using var failing = endpoint.CreateHttpClient(new RefusingFake());
            for (var call = 0; call < 8; call++)
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => failing.GetAsync("/", TestContext.Current.CancellationToken));
            }
        }

        using var fresh = endpoint.CreateHttpClient(new RefusingFake());
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => fresh.GetAsync("/", TestContext.Current.CancellationToken));
        Assert.NotEqual(typeof(Bazaar.Resilience.HttpResilienceException), ex.GetType());
    }

    private sealed class RefusingFake : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("down"));
    }

    [Fact]
    public void Loopback_http_is_allowed_for_the_development_endpoint()
    {
        using var handler = ServerEndpoint.Development.CreateHandler();
        Assert.IsType<HttpClientHandler>(handler);
    }

    [Fact]
    public void The_development_endpoint_uses_the_localhost_name_the_sign_in_passkey_is_bound_to()
    {
        Assert.Equal("localhost", ServerEndpoint.Development.BaseAddress.Host);
        Assert.Null(ServerEndpoint.Development.RefusalReason());
    }
}

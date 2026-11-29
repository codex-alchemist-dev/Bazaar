using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.Fcm.Tests;

public sealed class FcmWakeChannelTests : IDisposable
{
    private const string _fcmUri = "https://fcm.googleapis.com/v1/projects/test-project/messages:send";
    private const string _tokenResponse = "{\"access_token\":\"tok-1\",\"expires_in\":3600,\"token_type\":\"Bearer\"}";
    private const string _sentReceipt = "{\"name\":\"projects/test-project/messages/0:1234\"}";

    private readonly TestServiceAccount _account = new();
    private readonly FakeHttpHandler _handler = new();
    private readonly FakeClock _clock = new();

    public void Dispose() => _account.Dispose();

    private FcmWakeChannel Channel() =>
        new(new ChannelId("fcm"), new HttpClient(_handler), _account.Options(), _clock);

    private static WakeRequest Wake(string key = "wake-1", string recipient = "device-token-abc") =>
        new(key, new ChannelId("fcm"), recipient, new WakeKind("mention"));

    [Fact]
    public void Constructor_rejects_null_http_and_null_options()
    {
        Assert.Throws<ArgumentNullException>(() => new FcmWakeChannel(new ChannelId("fcm"), null!, _account.Options(), _clock));
        Assert.Throws<ArgumentNullException>(() => new FcmWakeChannel(new ChannelId("fcm"), new HttpClient(_handler), null!, _clock));
    }

    [Fact]
    public void Constructor_fails_at_startup_when_the_credential_is_missing()
    {
        var options = new FcmOptions("test-project", System.IO.Path.Combine(System.IO.Path.GetTempPath(), "missing.json"));

        var ex = Assert.Throws<InvalidOperationException>(() => new FcmWakeChannel(new ChannelId("fcm"), new HttpClient(_handler), options, _clock));

        Assert.Contains("Bazaar:Push:Fcm:ServiceAccountFile", ex.Message);
    }

    [Fact]
    public void Channel_kind_is_wake()
    {
        Assert.Equal("wake", Channel().Kind.Value);
    }

    [Fact]
    public async Task Token_request_goes_to_token_uri_with_the_jwt_bearer_grant()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);

        await Channel().WakeAsync(Wake(), CancellationToken.None);

        var token = _handler.Sent[0];
        Assert.Equal(HttpMethod.Post, token.Method);
        Assert.Equal(TestServiceAccount.TokenUri, token.Uri.AbsoluteUri);
        var form = ParseForm(token.Body);
        Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", form["grant_type"]);
        Assert.False(string.IsNullOrEmpty(form["assertion"]));
    }

    [Fact]
    public async Task Assertion_is_an_rs256_jwt_with_iss_scope_and_aud_and_a_valid_signature()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);

        await Channel().WakeAsync(Wake(), CancellationToken.None);

        var jwt = ParseForm(_handler.Sent[0].Body)["assertion"];
        var parts = jwt.Split('.');
        Assert.Equal(3, parts.Length);

        using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
        Assert.Equal("RS256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("JWT", header.RootElement.GetProperty("typ").GetString());

        using var claims = JsonDocument.Parse(Base64UrlDecode(parts[1]));
        var root = claims.RootElement;
        Assert.Equal(TestServiceAccount.ClientEmail, root.GetProperty("iss").GetString());
        Assert.Equal("https://www.googleapis.com/auth/firebase.messaging", root.GetProperty("scope").GetString());
        Assert.Equal(TestServiceAccount.TokenUri, root.GetProperty("aud").GetString());
        var iat = root.GetProperty("iat").GetInt64();
        Assert.Equal(iat + 3600, root.GetProperty("exp").GetInt64());

        var signature = Base64UrlDecodeBytes(parts[2]);
        var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        Assert.True(_account.Rsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public async Task Access_token_is_cached_across_wakes()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);
        var channel = Channel();

        await channel.WakeAsync(Wake("wake-1"), CancellationToken.None);
        await channel.WakeAsync(Wake("wake-2"), CancellationToken.None);

        Assert.Equal(1, _handler.Sent.Count(r => r.Uri.AbsoluteUri == TestServiceAccount.TokenUri));
        Assert.Equal(2, _handler.Sent.Count(r => r.Uri.AbsoluteUri == _fcmUri));
    }

    [Fact]
    public async Task Access_token_is_requested_again_after_expiry()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);
        _handler.Respond(HttpStatusCode.OK, "{\"access_token\":\"tok-2\",\"expires_in\":3600}");
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);
        var channel = Channel();
        await channel.WakeAsync(Wake("wake-1"), CancellationToken.None);

        _clock.Advance(TimeSpan.FromSeconds(3600));
        await channel.WakeAsync(Wake("wake-2"), CancellationToken.None);

        Assert.Equal(2, _handler.Sent.Count(r => r.Uri.AbsoluteUri == TestServiceAccount.TokenUri));
        Assert.Equal("Bearer tok-2", _handler.Sent.Last().Authorization);
    }

    [Fact]
    public async Task Send_posts_the_exact_content_free_message_with_the_bearer_token()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);

        await Channel().WakeAsync(Wake(), CancellationToken.None);

        var send = _handler.Sent[1];
        Assert.Equal(HttpMethod.Post, send.Method);
        Assert.Equal(_fcmUri, send.Uri.AbsoluteUri);
        Assert.Equal("Bearer tok-1", send.Authorization);
        Assert.Equal("application/json", send.ContentType);
        Assert.Equal("{\"message\":{\"token\":\"device-token-abc\",\"data\":{\"kind\":\"mention\"}}}", send.Body);
    }

    [Fact]
    public async Task Receipt_carries_the_message_name_and_the_key()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);

        var receipt = await Channel().WakeAsync(Wake("wake-9"), CancellationToken.None);

        Assert.Equal("wake-9", receipt.Key);
        Assert.Equal("projects/test-project/messages/0:1234", receipt.ChannelMessageId);
        Assert.False(receipt.AlreadySent);
    }

    [Fact]
    public async Task Blank_recipient_is_refused_without_a_request()
    {
        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => Channel().WakeAsync(Wake(recipient: " "), CancellationToken.None));

        Assert.Equal("The FCM registration token is missing.", ex.Failure.Reason);
        Assert.False(ex.Failure.Retryable);
        Assert.Empty(_handler.Sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":{\"status\":\"UNREGISTERED\"}}")]
    [InlineData(HttpStatusCode.BadRequest, "{\"error\":{\"status\":\"INVALID_ARGUMENT\"}}")]
    public async Task Invalid_device_token_is_not_retryable(HttpStatusCode status, string body)
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(status, body);

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => Channel().WakeAsync(Wake(), CancellationToken.None));

        Assert.False(ex.Failure.Retryable);
        Assert.Equal("The FCM registration token is no longer valid.", ex.Failure.Reason);
        Assert.Equal("wake-1", ex.Failure.Key);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "30", 30)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "45", 45)]
    public async Task Throttling_and_outages_are_retryable_with_retry_after(HttpStatusCode status, string header, int seconds)
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(status, "{}", ("Retry-After", header));

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => Channel().WakeAsync(Wake(), CancellationToken.None));

        Assert.True(ex.Failure.Retryable);
        Assert.Equal(TimeSpan.FromSeconds(seconds), ex.Failure.RetryAfter);
    }

    [Fact]
    public async Task Refused_credential_is_not_retryable_and_drops_the_cached_token()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.Unauthorized, "{}");
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Respond(HttpStatusCode.OK, _sentReceipt);
        var channel = Channel();

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(Wake("wake-1"), CancellationToken.None));
        Assert.False(ex.Failure.Retryable);
        Assert.Equal("The FCM credential was refused.", ex.Failure.Reason);

        await channel.WakeAsync(Wake("wake-2"), CancellationToken.None);

        Assert.Equal(2, _handler.Sent.Count(r => r.Uri.AbsoluteUri == TestServiceAccount.TokenUri));
    }

    [Fact]
    public async Task Network_failure_is_retryable()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.Fail(new HttpRequestException("connection reset"));

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => Channel().WakeAsync(Wake(), CancellationToken.None));

        Assert.True(ex.Failure.Retryable);
    }

    [Fact]
    public async Task Redirected_send_is_refused()
    {
        _handler.Respond(HttpStatusCode.OK, _tokenResponse);
        _handler.RespondAsRedirectedTo(new Uri("https://evil.example.test/v1/messages:send"));

        var ex = await Assert.ThrowsAsync<DeliveryFailedException>(() => Channel().WakeAsync(Wake(), CancellationToken.None));

        Assert.False(ex.Failure.Retryable);
        Assert.Equal("The FCM send was redirected and refused.", ex.Failure.Reason);
    }

    [Fact]
    public async Task Caller_cancellation_passes_through()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Channel().WakeAsync(Wake(), cts.Token));
    }

    private static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(
            parts => Uri.UnescapeDataString(parts[0]),
            parts => Uri.UnescapeDataString(parts[1]));

    private static byte[] Base64UrlDecodeBytes(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4);
        return Convert.FromBase64String(base64);
    }

    private static string Base64UrlDecode(string value) => Encoding.UTF8.GetString(Base64UrlDecodeBytes(value));
}

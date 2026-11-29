using System.Net;
using System.Net.Http.Headers;
using Bazaar.Server.Notifications.UnifiedPush;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.UnifiedPush.Tests;

/// <summary>An in-memory handler that records each request body and answers with a supplied response. No network.</summary>
internal sealed class FakeHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public List<string> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
        return respond();
    }
}

public sealed class UnifiedPushWakeChannelTests
{
    private const string _endpoint = "https://push.example.test/up/abc123";

    private static readonly ChannelId _channelId = new("unifiedpush");

    private static WakeRequest Wake(string recipient = _endpoint, string key = "wake-1") =>
        new(key, _channelId, recipient, new WakeKind("mention"));

    private static (UnifiedPushWakeChannel Channel, FakeHandler Handler) Build(
        Func<HttpResponseMessage> respond,
        bool allowHttp = false)
    {
        var handler = new FakeHandler(respond);
        var channel = new UnifiedPushWakeChannel(_channelId, new HttpClient(handler), new UnifiedPushOptions(allowHttp));
        return (channel, handler);
    }

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code);

    [Fact]
    public async Task A_2xx_sends_one_post_whose_body_is_the_kind_only()
    {
        var (channel, handler) = Build(() => Status(HttpStatusCode.OK));

        var receipt = await channel.WakeAsync(Wake(), CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(_endpoint, request.RequestUri!.ToString());
        Assert.Equal("mention", Assert.Single(handler.Bodies));
        Assert.Equal("text/plain", request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("wake-1", receipt.Key);
        Assert.False(receipt.AlreadySent);
    }

    [Fact]
    public async Task The_body_contains_no_key_and_no_recipient()
    {
        var (channel, handler) = Build(() => Status(HttpStatusCode.Created));

        await channel.WakeAsync(Wake(key: "secret-key-42"), CancellationToken.None);

        var body = Assert.Single(handler.Bodies);
        Assert.Equal("mention", body);
        Assert.DoesNotContain("secret-key-42", body);
        Assert.DoesNotContain("push.example.test", body);
        Assert.DoesNotContain("up/abc123", body);
    }

    [Fact]
    public void The_constructor_rejects_null_http_and_null_options()
    {
        Assert.Throws<ArgumentNullException>(() => new UnifiedPushWakeChannel(_channelId, null!, new UnifiedPushOptions()));
        Assert.Throws<ArgumentNullException>(() => new UnifiedPushWakeChannel(_channelId, new HttpClient(), null!));
    }

    [Fact]
    public void The_channel_reports_its_id_and_the_wake_kind()
    {
        var (channel, _) = Build(() => Status(HttpStatusCode.OK));

        Assert.Equal(_channelId, channel.Id);
        Assert.Equal("wake", channel.Kind.Value);
    }

    [Fact]
    public async Task Https_is_accepted()
    {
        var (channel, handler) = Build(() => Status(HttpStatusCode.OK));

        await channel.WakeAsync(Wake("https://push.example.test/up"), CancellationToken.None);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Http_is_refused_unless_allowed()
    {
        var (refused, refusedHandler) = Build(() => Status(HttpStatusCode.OK));
        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(
            () => refused.WakeAsync(Wake("http://push.example.test/up"), CancellationToken.None));
        AssertRefused(failure, "wake-1");
        Assert.Empty(refusedHandler.Requests);

        var (allowed, allowedHandler) = Build(() => Status(HttpStatusCode.OK), allowHttp: true);
        await allowed.WakeAsync(Wake("http://push.example.test/up"), CancellationToken.None);
        Assert.Single(allowedHandler.Requests);
    }

    [Theory]
    [InlineData("ftp://push.example.test/up")]
    [InlineData("https://user:pass@push.example.test/up")]
    [InlineData("https://localhost/up")]
    [InlineData("https://LOCALHOST/up")]
    [InlineData("https://app.localhost/up")]
    [InlineData("https://10.0.0.1/up")]
    [InlineData("https://127.0.0.1/up")]
    [InlineData("https://169.254.1.1/up")]
    [InlineData("https://172.16.0.1/up")]
    [InlineData("https://192.168.1.1/up")]
    [InlineData("https://[::1]/up")]
    [InlineData("https://[fd00::1]/up")]
    [InlineData("https://[fe80::1]/up")]
    [InlineData("https://[::ffff:127.0.0.1]/up")]
    [InlineData("https://0.0.0.0/up")]
    [InlineData("not a uri")]
    [InlineData("")]
    public async Task Disallowed_endpoints_are_refused_without_a_request(string endpoint)
    {
        var (channel, handler) = Build(() => Status(HttpStatusCode.OK), allowHttp: true);

        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(
            () => channel.WakeAsync(Wake(endpoint), CancellationToken.None));

        AssertRefused(failure, "wake-1");
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_public_ip_literal_is_accepted()
    {
        var (channel, handler) = Build(() => Status(HttpStatusCode.OK));

        await channel.WakeAsync(Wake("https://93.184.216.34/up"), CancellationToken.None);

        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task Gone_endpoints_are_not_retryable(HttpStatusCode code)
    {
        var (channel, _) = Build(() => Status(code));

        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(Wake(), CancellationToken.None));

        Assert.Equal("wake-1", failure.Failure.Key);
        Assert.Equal("The UnifiedPush endpoint is gone.", failure.Failure.Reason);
        Assert.False(failure.Failure.Retryable);
        Assert.Null(failure.Failure.RetryAfter);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Busy_or_unavailable_endpoints_are_retryable(HttpStatusCode code)
    {
        var (channel, _) = Build(() => Status(code));

        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(Wake(), CancellationToken.None));

        Assert.True(failure.Failure.Retryable);
        Assert.Null(failure.Failure.RetryAfter);
    }

    [Fact]
    public async Task Retry_after_seconds_is_carried_into_the_failure()
    {
        var (channel, _) = Build(() =>
        {
            var response = Status(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(45));
            return response;
        });

        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(Wake(), CancellationToken.None));

        Assert.True(failure.Failure.Retryable);
        Assert.Equal(TimeSpan.FromSeconds(45), failure.Failure.RetryAfter);
    }

    [Fact]
    public async Task A_bad_request_is_not_retryable()
    {
        var (channel, _) = Build(() => Status(HttpStatusCode.BadRequest));

        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(Wake(), CancellationToken.None));

        Assert.False(failure.Failure.Retryable);
        Assert.Equal("wake-1", failure.Failure.Key);
    }

    [Fact]
    public async Task A_network_error_is_retryable()
    {
        var channel = new UnifiedPushWakeChannel(
            _channelId,
            new HttpClient(new ThrowingHandler()),
            new UnifiedPushOptions());

        var failure = await Assert.ThrowsAsync<DeliveryFailedException>(() => channel.WakeAsync(Wake(), CancellationToken.None));

        Assert.True(failure.Failure.Retryable);
        Assert.Equal("wake-1", failure.Failure.Key);
    }

    [Fact]
    public async Task Caller_cancellation_passes_through_unchanged()
    {
        var channel = new UnifiedPushWakeChannel(
            _channelId,
            new HttpClient(new CancellingHandler()),
            new UnifiedPushOptions());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => channel.WakeAsync(Wake(), cts.Token));
    }

    [Fact]
    public async Task A_null_request_is_rejected()
    {
        var (channel, _) = Build(() => Status(HttpStatusCode.OK));

        await Assert.ThrowsAsync<ArgumentNullException>(() => channel.WakeAsync(null!, CancellationToken.None));
    }

    private static void AssertRefused(DeliveryFailedException failure, string key)
    {
        Assert.Equal(key, failure.Failure.Key);
        Assert.Equal("The UnifiedPush endpoint is not allowed.", failure.Failure.Reason);
        Assert.False(failure.Failure.Retryable);
        Assert.Null(failure.Failure.RetryAfter);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("simulated network failure");
    }

    private sealed class CancellingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromCanceled<HttpResponseMessage>(cancellationToken);
    }
}

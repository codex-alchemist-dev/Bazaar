using System.Net.Http.Headers;
using Bazaar.Resilience;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.Fcm;

/// <summary>
/// The server-side wake sender for Firebase Cloud Messaging HTTP v1 (docs/design/94-notifications-channel-registry.md, and
/// doc 02 C41). A wake is content-free: the FCM data payload carries the wake kind only, never a key, text, id or recipient.
/// The registration token travels in the message object, as FCM requires; it is never logged.
/// </summary>
/// <remarks>
/// The channel owns a token lock; the host disposes it at shutdown.
/// The host passes the <see cref="HttpClient"/>. Use <see cref="CreateClient"/> for it: that client does not follow redirects and
/// does not use a proxy. A response whose final URI differs from the one sent is refused as well.
/// </remarks>
public sealed class FcmWakeChannel : IWakeChannel, IDisposable
{
    private const string _sendUriPrefix = "https://fcm.googleapis.com/v1/projects/";
    private const string _sendUriSuffix = "/messages:send";

    private readonly HttpClient _http;
    private readonly Uri _sendUri;
    private readonly FcmAccessTokenSource _tokens;
    private readonly TimeProvider _clock;

    /// <summary>Creates the channel and loads the service account, so a missing or malformed credential fails at startup.</summary>
    /// <param name="id">The channel id the registry routes to.</param>
    /// <param name="http">The HTTP client. Use <see cref="CreateClient"/>.</param>
    /// <param name="options">The operator settings. They are validated here.</param>
    /// <param name="timeProvider">The clock for token expiry. Defaults to <see cref="TimeProvider.System"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="http"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A setting is missing, or the service-account file is missing or malformed.</exception>
    public FcmWakeChannel(ChannelId id, HttpClient http, FcmOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        FcmOptions.Validate(options);

        Id = id;
        _http = http;
        _clock = timeProvider ?? TimeProvider.System;
        _sendUri = new Uri(_sendUriPrefix + Uri.EscapeDataString(options.ProjectId!) + _sendUriSuffix, UriKind.Absolute);
        _tokens = new FcmAccessTokenSource(ServiceAccount.Load(options.ServiceAccountFile!), http, _clock);
    }

    /// <inheritdoc />
    public ChannelId Id { get; }

    /// <inheritdoc />
    public ChannelKind Kind { get; } = new("wake");

    /// <inheritdoc />
    public void Dispose() => _tokens.Dispose();

    /// <summary>Creates the HTTP client the channel should be given: no automatic redirects and no proxy.</summary>
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
        };
        return ResilientHttpClient.Create("notifications-fcm", HttpResilienceProfile.Push(), handler);
    }

    /// <inheritdoc />
    public async Task<DeliveryReceipt> WakeAsync(WakeRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Recipient))
        {
            throw Failure(request.Key, "The FCM registration token is missing.", retryable: false, retryAfter: null);
        }

        try
        {
            var token = await _tokens.GetTokenAsync(request.Key, ct).ConfigureAwait(false);
            using var content = new ByteArrayContent(FcmResponses.MessageBody(request.Recipient, request.Kind.Value));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, _sendUri) { Content = content };
            httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _http.SendAsync(httpRequest, ct).ConfigureAwait(false);
            if (response.RequestMessage?.RequestUri != _sendUri)
            {
                throw Failure(request.Key, "The FCM send was redirected and refused.", retryable: false, retryAfter: null);
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return Interpret(request.Key, response, body);
        }
        catch (HttpRequestException)
        {
            throw Failure(request.Key, "The FCM service could not be reached.", retryable: true, retryAfter: null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Failure(request.Key, "The FCM service did not answer in time.", retryable: true, retryAfter: null);
        }
    }

    private DeliveryReceipt Interpret(string key, HttpResponseMessage response, string body)
    {
        if (response.IsSuccessStatusCode)
        {
            return new DeliveryReceipt(key, FcmResponses.MessageName(body), AlreadySent: false);
        }

        var status = response.StatusCode;
        var errorStatus = FcmResponses.ErrorStatus(body);
        if ((status == System.Net.HttpStatusCode.NotFound && errorStatus == "UNREGISTERED")
            || (status == System.Net.HttpStatusCode.BadRequest && errorStatus == "INVALID_ARGUMENT"))
        {
            throw Failure(key, "The FCM registration token is no longer valid.", retryable: false, retryAfter: null);
        }

        if (status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            _tokens.Invalidate();
            throw Failure(key, "The FCM credential was refused.", retryable: false, retryAfter: null);
        }

        if (status == System.Net.HttpStatusCode.TooManyRequests || (int)status >= 500)
        {
            throw Failure(
                key,
                "The FCM service is busy or unavailable.",
                retryable: true,
                retryAfter: FcmResponses.RetryAfterOf(response.Headers.RetryAfter, _clock.GetUtcNow()));
        }

        throw Failure(key, $"The FCM send was rejected with status {(int)status}.", retryable: false, retryAfter: null);
    }

    private static DeliveryFailedException Failure(string key, string reason, bool retryable, TimeSpan? retryAfter) =>
        new(new DeliveryFailure(key, reason, retryable, retryAfter));
}

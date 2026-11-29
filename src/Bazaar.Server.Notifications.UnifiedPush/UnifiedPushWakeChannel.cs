using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.UnifiedPush;

/// <summary>
/// The UnifiedPush wake channel of the notification registry (docs/design/02-wire-protocol-and-sync.md, C41). The recipient of a
/// wake is the device's registered UnifiedPush endpoint URL. The channel POSTs a content-free wake to that endpoint: the body is
/// the wake kind and nothing else, with no key, recipient, text or id.
/// </summary>
/// <remarks>
/// The endpoint is checked by its literal form only. Host names are not resolved here, so DNS rebinding (a name that resolves to a
/// private address) is NOT covered by this check. The HTTP client is supplied by the host, which should not follow redirects to
/// other hosts for this channel.
/// </remarks>
public sealed class UnifiedPushWakeChannel(ChannelId id, HttpClient http, UnifiedPushOptions options) : IWakeChannel
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly UnifiedPushOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public ChannelId Id { get; } = id;

    /// <inheritdoc />
    public ChannelKind Kind { get; } = new("wake");

    /// <inheritdoc />
    /// <exception cref="DeliveryFailedException">
    /// The endpoint is not allowed, the endpoint is gone, the endpoint refused the wake, or the endpoint could not be reached.
    /// </exception>
    public async Task<DeliveryReceipt> WakeAsync(WakeRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = ValidateEndpoint(request, _options.AllowHttp);

        using var message = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Kind.Value)),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        message.Headers.Add("TTL", "0");

        try
        {
            using var response = await _http.SendAsync(message, ct).ConfigureAwait(false);
            return ToReceipt(request, response);
        }
        catch (HttpRequestException)
        {
            throw Failure(request.Key, "The UnifiedPush endpoint could not be reached.", retryable: true, retryAfter: null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Failure(request.Key, "The UnifiedPush endpoint did not answer in time.", retryable: true, retryAfter: null);
        }
    }

    private static DeliveryReceipt ToReceipt(WakeRequest request, HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return new DeliveryReceipt(request.Key, string.Empty, AlreadySent: false);
        }

        var status = (int)response.StatusCode;
        if (status is 404 or 410)
        {
            throw Failure(request.Key, "The UnifiedPush endpoint is gone.", retryable: false, retryAfter: null);
        }

        if (status == 429 || status >= 500)
        {
            throw Failure(
                request.Key,
                $"The UnifiedPush endpoint is busy or unavailable (status {status}).",
                retryable: true,
                retryAfter: RetryAfterOf(response.Headers.RetryAfter));
        }

        throw Failure(request.Key, $"The UnifiedPush endpoint refused the wake (status {status}).", retryable: false, retryAfter: null);
    }

    private static TimeSpan? RetryAfterOf(RetryConditionHeaderValue? header)
    {
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta;
        }

        if (header.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static Uri ValidateEndpoint(WakeRequest request, bool allowHttp)
    {
        var endpoint = request.Recipient;
        if (string.IsNullOrWhiteSpace(endpoint)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || !IsAllowed(uri, allowHttp))
        {
            throw Failure(request.Key, "The UnifiedPush endpoint is not allowed.", retryable: false, retryAfter: null);
        }

        return uri;
    }

    private static bool IsAllowed(Uri uri, bool allowHttp)
    {
        var schemeAllowed = uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp);
        if (!schemeAllowed || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.DnsSafeHost;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !IPAddress.TryParse(host, out var address) || !IsForbiddenAddress(address);
    }

    private static bool IsForbiddenAddress(IPAddress address)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] is 0 or 10 or 127
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // fe80::/10 link-local, fec0::/10 site-local (deprecated), fc00::/7 unique local.
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (ip.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    private static DeliveryFailedException Failure(string key, string reason, bool retryable, TimeSpan? retryAfter) =>
        new(new DeliveryFailure(key, reason, retryable, retryAfter));
}

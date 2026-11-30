using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Bazaar.Resilience;
using Cdax.Notifications;

namespace Bazaar.Server.Notifications.UnifiedPush;

/// <summary>
/// The UnifiedPush wake channel of the notification registry (docs/design/02-wire-protocol-and-sync.md, C41). The recipient of a
/// wake is the device's registered UnifiedPush endpoint URL. The channel POSTs a content-free wake to that endpoint: the body is
/// the wake kind and nothing else, with no key, recipient, text or id.
/// </summary>
/// <remarks>
/// Endpoints come from devices, so they are untrusted. The channel owns its HTTP client and enforces three rules:
/// the literal endpoint is checked first; the host name is resolved here and every address is checked, and the connection goes to
/// an allowed address only, which closes DNS rebinding; and redirects are never followed. Loopback, private, link-local,
/// unique-local, shared (100.64/10) and unspecified addresses are refused in both IPv4 and IPv6, including IPv4-mapped and the
/// NAT64 and 6to4 forms that embed an IPv4 address. The proxy is never used, because a proxy would bypass the address check.
/// </remarks>
public sealed class UnifiedPushWakeChannel : IWakeChannel, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly UnifiedPushOptions _options;

    /// <summary>Creates a channel that owns its HTTP client, with the address checks and no redirects.</summary>
    public UnifiedPushWakeChannel(ChannelId id, UnifiedPushOptions options)
        : this(id, CreateOwnedClient(options, DefaultResolveAsync), options, ownsHttp: true)
    {
    }

    /// <summary>Creates a channel over a supplied client. The caller owns that client; the channel does not dispose it.</summary>
    internal UnifiedPushWakeChannel(ChannelId id, HttpClient http, UnifiedPushOptions options)
        : this(id, http, options, ownsHttp: false)
    {
    }

    /// <summary>Creates a channel with a supplied host resolver, for tests of the address checks.</summary>
    internal UnifiedPushWakeChannel(ChannelId id, UnifiedPushOptions options, HostResolver resolve)
        : this(id, CreateOwnedClient(options, resolve), options, ownsHttp: true)
    {
    }

    private UnifiedPushWakeChannel(ChannelId id, HttpClient http, UnifiedPushOptions options, bool ownsHttp)
    {
        Id = id;
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _ownsHttp = ownsHttp;
        Kind = new ChannelKind("wake");
    }

    /// <summary>Resolves a host name to its addresses.</summary>
    internal delegate ValueTask<IPAddress[]> HostResolver(string host, CancellationToken ct);

    /// <inheritdoc />
    public ChannelId Id { get; }

    /// <inheritdoc />
    public ChannelKind Kind { get; }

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
        catch (Exception ex) when (ex is not DeliveryFailedException && IsRefusedConnection(ex))
        {
            throw Failure(request.Key, "The UnifiedPush endpoint is not allowed.", retryable: false, retryAfter: null);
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

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    /// <summary>Builds the handler and client that the channel owns: no redirects, no proxy, and a checked connect.</summary>
    internal static HttpClient CreateOwnedClient(UnifiedPushOptions options, HostResolver resolve)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ResilientHttpClient.Create("notifications-unifiedpush", HttpResilienceProfile.Push(), CreateHandler(resolve));
    }

    /// <summary>The handler with redirects off, the proxy off, and a connect step that checks every address.</summary>
    internal static SocketsHttpHandler CreateHandler(HostResolver resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = (context, ct) => ConnectAllowedAsync(context.DnsEndPoint, resolve, ct),
        };
    }

    /// <summary>Connects only to an allowed address of the host, so the address that was checked is the one connected to.</summary>
    internal static async ValueTask<Stream> ConnectAllowedAsync(DnsEndPoint endpoint, HostResolver resolve, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var addresses = AllowedAddresses(await resolve(endpoint.Host, ct).ConfigureAwait(false));

        Exception? last = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                last = ex;
            }
        }

        throw last ?? new EndpointRefusedException();
    }

    /// <summary>The addresses that may be connected to. Throws when there are none, so a refused host never gets a connection.</summary>
    internal static IReadOnlyList<IPAddress> AllowedAddresses(IEnumerable<IPAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var allowed = addresses.Where(a => !IsForbiddenAddress(a)).ToArray();
        return allowed.Length > 0 ? allowed : throw new EndpointRefusedException();
    }

    /// <summary>True when the address must never be connected to.</summary>
    internal static bool IsForbiddenAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            return IsForbiddenIPv4(address.MapToIPv4());
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return IsForbiddenIPv4(address);
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return true;
        }

        if (address.Equals(IPAddress.IPv6None) || IPAddress.IPv6Any.Equals(address) || IPAddress.IsLoopback(address))
        {
            return true;
        }

        var b = address.GetAddressBytes();
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || (b[0] & 0xFE) == 0xFC)
        {
            return true; // fe80::/10 link-local, fec0::/10 site-local, fc00::/7 unique local
        }

        // NAT64 well-known prefix 64:ff9b::/96 and 6to4 2002::/16 both embed an IPv4 address that could be private.
        if (IsPrefix(b, [0x00, 0x64, 0xFF, 0x9B, 0, 0, 0, 0, 0, 0, 0, 0]))
        {
            return IsForbiddenIPv4(new IPAddress(b.AsSpan(12, 4)));
        }

        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return IsForbiddenIPv4(new IPAddress(b.AsSpan(2, 4)));
        }

        return false;
    }

    private static bool IsForbiddenIPv4(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b[0] is 0 or 10 or 127
            || (b[0] == 100 && b[1] is >= 64 and <= 127)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || b[0] >= 224;
    }

    private static bool IsPrefix(byte[] bytes, byte[] prefix)
    {
        for (var i = 0; i < prefix.Length; i++)
        {
            if (bytes[i] != prefix[i])
            {
                return false;
            }
        }

        return true;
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
            || !IsAllowedLiteral(uri, allowHttp))
        {
            throw Failure(request.Key, "The UnifiedPush endpoint is not allowed.", retryable: false, retryAfter: null);
        }

        return uri;
    }

    private static bool IsAllowedLiteral(Uri uri, bool allowHttp)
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

    private static bool IsRefusedConnection(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is EndpointRefusedException)
            {
                return true;
            }
        }

        return false;
    }

    private static async ValueTask<IPAddress[]> DefaultResolveAsync(string host, CancellationToken ct) =>
        await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);

    private static DeliveryFailedException Failure(string key, string reason, bool retryable, TimeSpan? retryAfter) =>
        new(new DeliveryFailure(key, reason, retryable, retryAfter));
}

/// <summary>Thrown inside the connect step when a host resolves to no allowed address. It never leaves the channel.</summary>
internal sealed class EndpointRefusedException : Exception
{
    public EndpointRefusedException()
        : base("The UnifiedPush endpoint resolves only to addresses that are not allowed.")
    {
    }
}

using Bazaar.CompanyIdentity;
using Bazaar.Resilience;

namespace Bazaar.Client.Abstractions.Server;

/// <summary>
/// Where the client reaches its Bazaar.Server, the bearer credential it sends with each HTTP request, and the key-hash pin of
/// the server (<see cref="ServerPin"/>). An https address needs a pin; the Development endpoint is plaintext loopback and has none.
/// </summary>
public sealed record ServerEndpoint(Uri BaseAddress, string? Credential = null, string? KeyHashPin = null)
{
    private readonly string? _credential = Credential;

    /// <summary>
    /// The bearer credential sent with each request. An explicit value wins; otherwise it is the signed-in session's current access
    /// token (<see cref="ClientCredential"/>), read at the moment of each request so a refreshed token reaches every client built earlier.
    /// </summary>
    public string? Credential
    {
        get => _credential ?? ClientCredential.Current;
        init => _credential = value;
    }

    /// <summary>
    /// Local debug default: a server on this machine over plaintext loopback, with no credential. It says localhost, not 127.0.0.1, because the sign-in passkey is bound to the localhost relying-party id (doc 32). Release builds never use it;
    /// they connect to the server they were built for (<see cref="ClientServer.ConnectToCompanyServer"/>).
    /// </summary>
    public static ServerEndpoint Development { get; } = new(new Uri("http://localhost:8080/"));

    /// <summary>
    /// The reason this endpoint must not be contacted, or null when it may be. An https endpoint needs a pin. Plain http is
    /// allowed only on loopback. Fails closed without throwing, so building a client never fails; each request is refused instead.
    /// </summary>
    public string? RefusalReason()
    {
        if (string.Equals(BaseAddress.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return ServerPin.IsWellFormed(KeyHashPin)
                ? null
                : "This server address is https but the build carries no valid key-hash pin. Refusing to connect.";

        if (string.Equals(BaseAddress.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && BaseAddress.IsLoopback)
            return null;

        return "Plain http is allowed only on loopback. Refusing to connect.";
    }

    /// <summary>Creates an HTTP client for this endpoint. Requests to a refused endpoint fail without touching the network.</summary>
    public HttpClient CreateHttpClient() => CreateHttpClient(null);

    /// <summary>
    /// Creates an HTTP client for this endpoint over <paramref name="handler"/> (a test seam; null means <see cref="CreateHandler"/>).
    /// Every call carries the client resilience profile: timeouts, jittered retries of safe calls, a breaker and a concurrency cap.
    /// A client over a supplied handler gets its own breaker and gate state, so a fake upstream's failures never trip the
    /// process-wide breaker that the real server's clients share.
    /// </summary>
    public HttpClient CreateHttpClient(HttpMessageHandler? handler) =>
        ResilientHttpClient.Create(
            "client-server",
            ClientHttpProfiles.Server,
            handler ?? CreateHandler(),
            BaseAddress,
            handler is null ? null : new ResilienceRegistry());

    /// <summary>
    /// The handler for this endpoint: a pinned handler for https, the platform default for loopback http, and a handler that
    /// refuses every request for anything else.
    /// </summary>
    public HttpMessageHandler CreateHandler()
    {
        var refusal = RefusalReason();
        if (refusal is not null) return new RefusingHandler(refusal);

        return string.Equals(BaseAddress.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? ServerPin.CreatePinnedHandler(KeyHashPin!)
            : new HttpClientHandler();
    }

    /// <summary>Refuses every request with the reason, before any connection is made. The refusal is a transport failure, so callers that map transport failures (such as the tile source) treat it as no data.</summary>
    private sealed class RefusingHandler(string reason) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException(reason));
    }
}

/// <summary>The resilience profiles of the client's own HTTP calls to its server. Operators of a client build may not change them.</summary>
public static class ClientHttpProfiles
{
    /// <summary>Short request and response calls: a total deadline, a few jittered retries of safe calls, a breaker.</summary>
    public static HttpResilienceProfile Server { get; } = new()
    {
        Mode = HttpResilienceMode.Request,
        TotalTimeout = TimeSpan.FromSeconds(60),
        AttemptTimeout = TimeSpan.FromSeconds(30),
        IdleTimeout = TimeSpan.FromSeconds(30),
        MaxRetries = 2,
        MaxConcurrency = 16,
    };

    /// <summary>Blob transfers: no total deadline, a stall ends them instead, and they are never retried by the guard.</summary>
    public static HttpResilienceProfile Blob { get; } = new()
    {
        Mode = HttpResilienceMode.Streaming,
        AttemptTimeout = TimeSpan.FromSeconds(60),
        IdleTimeout = TimeSpan.FromSeconds(60),
        MaxRetries = 0,
        MaxConcurrency = 4,
    };
}

/// <summary>
/// The access token of the person signed in on this device, shared by every client the head builds (doc 32 section 5, doc 45 section 2.6).
/// A head registers one source after start-up; the source returns the current token (refreshed when near expiry), or null when signed out.
/// </summary>
public static class ClientCredential
{
    private static Func<string?>? _source;

    /// <summary>The token in effect now, or null when signed out or no head registered a source.</summary>
    public static string? Current => Volatile.Read(ref _source)?.Invoke();

    /// <summary>Registers the source of the access token. A later call replaces the earlier one.</summary>
    public static void Use(Func<string?> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Volatile.Write(ref _source, source);
    }

    /// <summary>Forgets the source, so requests go out without a token (tests and sign-out of the whole process).</summary>
    public static void Clear() => Volatile.Write(ref _source, null);
}

/// <summary>
/// The endpoint this client process talks to. A head sets it once at startup; panes built afterwards use it. It
/// is shared by every head, so the Windows and Android shells configure the same thing.
/// </summary>
public static class ClientServer
{
    private static ServerEndpoint _current = ServerEndpoint.Development;

    /// <summary>The endpoint in effect now. Starts at <see cref="ServerEndpoint.Development"/>.</summary>
    public static ServerEndpoint Current => Volatile.Read(ref _current);

    /// <summary>Replaces the endpoint. Clients built before the call keep the endpoint they were given.</summary>
    public static void Use(ServerEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        Volatile.Write(ref _current, endpoint);
    }

    /// <summary>
    /// Points the client at the server this build was made for (doc 37 section 4a). A debug build with no identity keeps
    /// <see cref="ServerEndpoint.Development"/>. A release build with no identity throws, so it fails closed instead of guessing.
    /// </summary>
    /// <exception cref="InvalidOperationException">A release build carries no company server identity.</exception>
    public static void ConnectToCompanyServer()
    {
        if (CompanyBuildIdentity.Address is { } address)
        {
            // The pin is part of the identity. Without a valid one, the build cannot prove it reached its own server, so refuse
            // in every configuration, debug included.
            var pin = CompanyBuildIdentity.KeyHashPin;
            if (!ServerPin.IsWellFormed(pin))
                throw new InvalidOperationException("This client build has a server address but no valid key-hash pin. Refusing to connect.");
            var endpoint = new ServerEndpoint(address, KeyHashPin: pin);
            var refusal = endpoint.RefusalReason();
            if (refusal is not null) throw new InvalidOperationException(refusal);
            Use(endpoint);
            return;
        }

#if !DEBUG
        throw new InvalidOperationException(
            "This client build has no company server identity. Build it from its company server (doc 37 section 4a).");
#endif
    }
}

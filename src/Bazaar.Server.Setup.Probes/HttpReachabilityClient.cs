using Bazaar.Resilience;
namespace Bazaar.Server.Setup.Probes;

/// <summary>
/// <see cref="IReachabilityClient"/> over HTTP. A <c>HEAD</c> with no credentials, no redirect following and the caller's limit. Any
/// status code is reachable. A refused connection, a failed TLS handshake or a timeout is not.
/// </summary>
public sealed class HttpReachabilityClient(HttpMessageHandler? handler = null) : IReachabilityClient, IDisposable
{
    // The caller's limit is the deadline of each probe, so the guard adds only a breaker-free single try.
    private readonly HttpClient _client = ResilientHttpClient.Create(
        "setup-reachability",
        new HttpResilienceProfile
        {
            Mode = HttpResilienceMode.Streaming,
            AttemptTimeout = HttpResilienceFloor.MaxAttemptTimeout,
            MaxRetries = 0,
            BreakerBreakDuration = TimeSpan.Zero,
            MaxConcurrency = 16,
        },
        handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });

    /// <inheritdoc />
    public async Task<bool> IsReachableAsync(Uri url, TimeSpan limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(limit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}

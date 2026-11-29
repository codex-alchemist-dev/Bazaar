namespace Bazaar.Server.Setup.Probes;

/// <summary>
/// <see cref="IReachabilityClient"/> over HTTP. A <c>HEAD</c> with no credentials, no redirect following and the caller's limit. Any
/// status code is reachable. A refused connection, a failed TLS handshake or a timeout is not.
/// </summary>
public sealed class HttpReachabilityClient(HttpMessageHandler? handler = null) : IReachabilityClient, IDisposable
{
    private readonly HttpClient _client = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }, disposeHandler: true)
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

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

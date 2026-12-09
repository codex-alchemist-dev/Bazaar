using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bazaar.Server.VmEgress.Matching;

namespace Bazaar.Server.VmEgress.Proxy;

/// <summary>
/// One agent's host proxy (doc 16 WP9, layer 2). Speaks HTTP CONNECT and plain HTTP forwarding on raw sockets. Every request
/// is checked against the agent's allowlist; the proxy resolves names itself, refuses any answer that holds a private, loopback,
/// link-local, multicast or metadata address, and connects to the address it checked, so a second DNS answer cannot redirect
/// the connection (DNS rebinding). <see cref="Stop"/> closes the listener and every open connection at once.
/// </summary>
public sealed class AgentEgressProxy : IAsyncDisposable
{
    private static readonly string[] _hopByHop =
    [
        "connection", "proxy-connection", "proxy-authorization", "proxy-authenticate", "keep-alive", "te", "trailer", "upgrade", "host",
    ];

    private readonly string _agentId;
    private readonly IPAddress _listenAddress;
    private readonly int _requestedPort;
    private readonly VmEgressOptions _options;
    private readonly EgressAuditor _auditor;
    private readonly IReadOnlyList<IProxyRequestFilter> _filters;
    private readonly EgressDeciderPipeline _decider;
    private readonly IHostResolver _resolver;
    private readonly IUpstreamConnector _connector;
    private readonly ILocalAddressSource _localAddresses;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Socket, byte> _open = new();
    private readonly ConcurrentDictionary<Task, byte> _handlers = new();
    private readonly ConcurrentDictionary<Socket, Flow> _flows = new();
    private TcpListener? _listener;
    private Task _flush = Task.CompletedTask;
    private Task _acceptLoop = Task.CompletedTask;
    private Allowlist _allowlist;
    private int _active;
    private int _stopped;

    /// <summary>Creates a proxy for one agent. It listens only once <see cref="Start"/> is called.</summary>
    public AgentEgressProxy(
        string agentId,
        IPAddress listenAddress,
        int port,
        Allowlist allowlist,
        VmEgressOptions options,
        EgressAuditor auditor,
        IReadOnlyList<IProxyRequestFilter>? filters = null,
        EgressDeciderPipeline? decider = null)
        : this(agentId, listenAddress, port, allowlist, options, auditor, filters, new SystemHostResolver(), new SocketUpstreamConnector(), new SystemLocalAddressSource(), decider)
    {
    }

    internal AgentEgressProxy(
        string agentId,
        IPAddress listenAddress,
        int port,
        Allowlist allowlist,
        VmEgressOptions options,
        EgressAuditor auditor,
        IReadOnlyList<IProxyRequestFilter>? filters,
        IHostResolver resolver,
        IUpstreamConnector connector,
        ILocalAddressSource localAddresses,
        EgressDeciderPipeline? decider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        options.Validate();
        _agentId = agentId;
        _listenAddress = listenAddress ?? throw new ArgumentNullException(nameof(listenAddress));
        _requestedPort = port;
        _allowlist = allowlist ?? throw new ArgumentNullException(nameof(allowlist));
        _options = options;
        _auditor = auditor ?? throw new ArgumentNullException(nameof(auditor));
        _filters = filters ?? [];
        // No pipeline means no decider: every request that passes the allowlist is then refused (fail closed, doc 16 WP9).
        _decider = decider ?? new EgressDeciderPipeline(null, null, null, options, TimeProvider.System);
        _resolver = resolver;
        _connector = connector;
        _localAddresses = localAddresses ?? throw new ArgumentNullException(nameof(localAddresses));
    }

    /// <summary>The address the proxy listens on.</summary>
    public IPAddress ListenAddress => _listenAddress;

    /// <summary>The bound endpoint, once started.</summary>
    public IPEndPoint? LocalEndPoint => _listener?.LocalEndpoint as IPEndPoint;

    /// <summary>True once <see cref="Stop"/> has run. A stopped proxy cannot be restarted; make a new one.</summary>
    public bool IsStopped => Volatile.Read(ref _stopped) != 0;

    /// <summary>Connections currently being served.</summary>
    public int ActiveConnections => Volatile.Read(ref _active);

    /// <summary>Starts listening and returns the bound endpoint.</summary>
    public IPEndPoint Start()
    {
        ObjectDisposedException.ThrowIf(IsStopped, this);
        if (_listener is not null)
        {
            return LocalEndPoint!;
        }

        var listener = new TcpListener(_listenAddress, _requestedPort);
        listener.Start(backlog: Math.Max(16, _options.MaxConnectionsPerAgent));
        _listener = listener;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener));
        return LocalEndPoint!;
    }

    /// <summary>Replaces the allowlist. New requests see it at once, and open connections to destinations it no longer allows are closed.</summary>
    public void UpdateAllowlist(Allowlist allowlist)
    {
        Volatile.Write(ref _allowlist, allowlist ?? throw new ArgumentNullException(nameof(allowlist)));

        // A shrink also ends tunnels and requests already open to a destination the new list no longer allows.
        foreach (var (client, flow) in _flows)
        {
            if (!allowlist.IsAllowed(flow.Host, flow.Port))
            {
                CloseNow(client);
                CloseNow(flow.Upstream);
            }
        }
    }

    /// <summary>
    /// Closes the listener and every open connection, client and upstream side, right now. Idempotent. This is the kill-switch path,
    /// so it does not wait for in-flight work and never throws.
    /// </summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        try
        {
            _stop.Cancel();
        }
        catch (AggregateException)
        {
            // Cancellation callbacks threw; the sockets below are closed regardless.
        }

        try
        {
            // A client whose handshake finished but whom the accept loop has not taken yet sits in the kernel backlog, where no
            // tracked socket covers it. Take those now and reset them, so none is left open on a listener that is going away.
            var listener = _listener;
            if (listener is not null)
            {
                while (listener.Pending())
                {
                    using var queued = listener.AcceptSocket();
                    queued.Close(0);
                }
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
        }

        try
        {
            _listener?.Stop();
        }
        catch (SocketException)
        {
        }

        foreach (var socket in _open.Keys)
        {
            CloseNow(socket);
        }

        // Rows held back by the audit rate limit are written as a summary now, not left until the next event.
        _flush = _auditor.FlushAsync(_agentId);
    }

    /// <summary>Stops, then waits briefly for handlers to finish.</summary>
    public async ValueTask DisposeAsync()
    {
        Stop();
        try
        {
            await Task.WhenAll([_acceptLoop, _flush, .. _handlers.Keys]).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return;
            }

            if (Interlocked.Increment(ref _active) > _options.MaxConnectionsPerAgent || !Track(client))
            {
                Interlocked.Decrement(ref _active);
                _open.TryRemove(client, out _);
                client.Dispose();
                continue;
            }

            var handler = HandleAsync(client);
            _handlers[handler] = 0;
            _ = handler.ContinueWith(t => _handlers.TryRemove(t, out _), TaskScheduler.Default);
        }
    }

    private async Task HandleAsync(Socket client)
    {
        try
        {
            await Task.Yield();
            await ServeAsync(client).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // The peer went away, a timeout fired, or Stop closed the socket. All of these just end the connection.
        }
        finally
        {
            Release(client);
            Interlocked.Decrement(ref _active);
        }
    }

    private async Task ServeAsync(Socket client)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(_options.MaxHeaderBytes);
        try
        {
            var filled = 0;
            var end = -1;
            using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                headerCts.CancelAfter(_options.HeaderTimeout);
                while (end < 0)
                {
                    if (filled == _options.MaxHeaderBytes)
                    {
                        await RespondAsync(client, 431, "Request Header Fields Too Large").ConfigureAwait(false);
                        return;
                    }

                    var n = await client.ReceiveAsync(buffer.AsMemory(filled, _options.MaxHeaderBytes - filled), SocketFlags.None, headerCts.Token).ConfigureAwait(false);
                    if (n == 0)
                    {
                        return;
                    }

                    filled += n;
                    end = RequestHead.FindEnd(buffer.AsSpan(0, filled));
                }
            }

            var error = RequestHead.TryParse(buffer.AsSpan(0, filled), end, _options.MaxHeaderCount, out var head);
            if (error != HeadError.None)
            {
                await RespondAsync(client, error == HeadError.TooManyHeaders ? 431 : 400, error == HeadError.TooManyHeaders ? "Request Header Fields Too Large" : "Bad Request").ConfigureAwait(false);
                return;
            }

            var leftover = buffer.AsMemory(end, filled - end);
            if (string.Equals(head.Method, "CONNECT", StringComparison.Ordinal))
            {
                await ServeConnectAsync(client, head, leftover).ConfigureAwait(false);
            }
            else
            {
                await ServePlainAsync(client, head, leftover).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task ServeConnectAsync(Socket client, RequestHead head, ReadOnlyMemory<byte> leftover)
    {
        if (!RequestTarget.TryParseAuthority(head.Target, 443, out var host, out var port))
        {
            await DenyAsync(client, 400, "Bad Request", "(unparsed)", 0, "bad-target").ConfigureAwait(false);
            return;
        }

        var digest = string.Empty;
        var upstream = await AdmitAsync(client, host, port, null, null, d => digest = d).ConfigureAwait(false);
        if (upstream is null)
        {
            return;
        }

        try
        {
            if (!RegisterFlow(client, upstream, host, port))
            {
                return;
            }

            await _auditor.AllowAsync(_agentId, host.Name, port, EgressDecisionReasons.Allowed, digest).ConfigureAwait(false);
            await SendAllAsync(client, "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), _stop.Token).ConfigureAwait(false);
            if (host.IsIpLiteral)
            {
                if (!leftover.IsEmpty)
                {
                    await SendAllAsync(upstream, leftover, _stop.Token).ConfigureAwait(false);
                }
            }
            else if (!await PinSniAsync(client, upstream, host, port, leftover).ConfigureAwait(false))
            {
                return;
            }

            await RelayAsync(client, upstream, closeAllOnUpstreamEof: false, clientBodyLimit: null, host.Name, port).ConfigureAwait(false);
        }
        finally
        {
            Release(upstream);
        }
    }

    /// <summary>
    /// Domain-fronting defence for a CONNECT to a name. Before any client byte goes upstream, reads the first bytes; when they
    /// begin a TLS handshake the ClientHello must name exactly the host the allowlist approved. Anything else (other
    /// protocols, which are allowed on an allowlisted host and port) is relayed unchanged. The bytes read are sent upstream
    /// once, in order. Returns false after a refusal (both sides are closed by the caller). A protocol where the server speaks
    /// first has to send something within the header timeout or the tunnel is closed.
    /// </summary>
    private async Task<bool> PinSniAsync(Socket client, Socket upstream, HostName host, int port, ReadOnlyMemory<byte> leftover)
    {
        // The head buffer can be larger than the TLS cap (it is an operator setting), so never drop leftover bytes.
        var peeked = ArrayPool<byte>.Shared.Rent(Math.Max(TlsClientHello.MaxBytes, leftover.Length));
        try
        {
            var filled = leftover.Length;
            leftover.Span.CopyTo(peeked);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            cts.CancelAfter(_options.HeaderTimeout < _options.IdleTimeout ? _options.HeaderTimeout : _options.IdleTimeout);
            TlsHelloResult result;
            while ((result = TlsClientHello.Parse(peeked.AsSpan(0, filled))).Status == TlsHelloStatus.NeedMore)
            {
                var n = await client.ReceiveAsync(peeked.AsMemory(filled), SocketFlags.None, cts.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    return false;
                }

                filled += n;
            }

            var why = result.Status switch
            {
                TlsHelloStatus.NotTls => null,
                TlsHelloStatus.Ok => HostName.TryNormalize(result.ServerName, out var sni) && !sni.IsIpLiteral
                    && string.Equals(sni.Name, host.Name, StringComparison.Ordinal) ? null : "sni-mismatch",
                TlsHelloStatus.MissingSni => "sni-missing",
                TlsHelloStatus.Ech => "ech-not-allowed",
                _ => "tls-malformed",
            };
            if (why is not null)
            {
                await _auditor.DenyAsync(_agentId, host.Name, port, why).ConfigureAwait(false);
                return false;
            }

            await SendAllAsync(upstream, peeked.AsMemory(0, filled), _stop.Token).ConfigureAwait(false);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(peeked);
        }
    }

    private async Task ServePlainAsync(Socket client, RequestHead head, ReadOnlyMemory<byte> leftover)
    {
        if (!RequestTarget.TryParseAbsoluteHttp(head.Target, out var host, out var port, out var path))
        {
            // Origin-form requests are not proxy requests; https must use CONNECT.
            await DenyAsync(client, 400, "Bad Request", "(unparsed)", 0, "not-a-proxy-request").ConfigureAwait(false);
            return;
        }

        var lengths = head.Headers.Where(h => h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).Distinct(StringComparer.Ordinal).ToList();
        var hasTransferEncoding = head.Headers.Any(h => h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase));
        if (lengths.Count > 1 || (lengths.Count == 1 && hasTransferEncoding) || lengths.Any(l => l.Length == 0 || l.Any(c => !char.IsAsciiDigit(c))))
        {
            await DenyAsync(client, 400, "Bad Request", host.Name, port, "ambiguous-body-framing").ConfigureAwait(false);
            return;
        }

        if (hasTransferEncoding)
        {
            // Chunked bodies are not parsed here, so there is no safe way to tell where the request ends.
            await DenyAsync(client, 501, "Not Implemented", host.Name, port, "transfer-encoding-not-supported").ConfigureAwait(false);
            return;
        }

        long bodyLength = 0;
        if (lengths.Count == 1 && !long.TryParse(lengths[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out bodyLength))
        {
            await DenyAsync(client, 400, "Bad Request", host.Name, port, "ambiguous-body-framing").ConfigureAwait(false);
            return;
        }

        if (leftover.Length > bodyLength)
        {
            // Bytes after the declared body are a second, pipelined request. It must never reach the upstream.
            await DenyAsync(client, 400, "Bad Request", host.Name, port, "pipelined-request").ConfigureAwait(false);
            return;
        }

        var digest = string.Empty;
        var upstream = await AdmitAsync(client, host, port, head.Method, path, d => digest = d).ConfigureAwait(false);
        if (upstream is null)
        {
            return;
        }

        try
        {
            if (!RegisterFlow(client, upstream, host, port))
            {
                return;
            }

            await ForwardPlainAsync(client, upstream, head, host, port, path, leftover, bodyLength, lengths.Count == 1, digest).ConfigureAwait(false);
        }
        finally
        {
            Release(upstream);
        }
    }

    private async Task ForwardPlainAsync(Socket client, Socket upstream, RequestHead head, HostName host, int port, string path, ReadOnlyMemory<byte> leftover, long bodyLength, bool hadLength, string digest)
    {
        var headers = head.Headers.Where(h => !_hopByHop.Contains(h.Key, StringComparer.OrdinalIgnoreCase)).ToList();
        var context = new ProxyRequestContext(_agentId, host.Name, port, head.Method, path, headers);
        foreach (var filter in _filters)
        {
            await filter.FilterAsync(context, _stop.Token).ConfigureAwait(false);
        }

        if (context.Rejected)
        {
            await DenyAsync(client, 403, "Forbidden", host.Name, port, "filter-rejected").ConfigureAwait(false);
            return;
        }

        // Filters must not break the framing the proxy checked, or smuggle a line break into the head.
        context.Headers.RemoveAll(h => h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase));
        if (context.Headers.Any(h => h.Key.Length == 0 || HasControl(h.Key) || h.Key.Contains(':', StringComparison.Ordinal) || HasControl(h.Value)))
        {
            await DenyAsync(client, 403, "Forbidden", host.Name, port, "filter-invalid-header").ConfigureAwait(false);
            return;
        }

        var authority = (host.Address?.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + host.Name + "]" : host.Name)
            + (port == 80 ? "" : ":" + port);
        var text = new StringBuilder()
            .Append(head.Method).Append(' ').Append(path).Append(" HTTP/1.1\r\nHost: ").Append(authority).Append("\r\n");
        foreach (var (name, value) in context.Headers)
        {
            if (!_hopByHop.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                text.Append(name).Append(": ").Append(value).Append("\r\n");
            }
        }

        if (hadLength)
        {
            text.Append("Content-Length: ").Append(bodyLength.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
        }

        text.Append("Connection: close\r\n\r\n");
        await _auditor.AllowAsync(_agentId, host.Name, port, EgressDecisionReasons.Allowed, digest).ConfigureAwait(false);
        await SendAllAsync(upstream, Encoding.UTF8.GetBytes(text.ToString()), _stop.Token).ConfigureAwait(false);
        if (!leftover.IsEmpty)
        {
            await SendAllAsync(upstream, leftover, _stop.Token).ConfigureAwait(false);
        }

        await RelayAsync(client, upstream, closeAllOnUpstreamEof: true, bodyLength - leftover.Length, host.Name, port).ConfigureAwait(false);
    }

    /// <summary>
    /// The checks every request passes: allowlist, then resolution, then the address refusals on every answer, then a connect to
    /// the pinned address. Sends the error response and returns null when any step fails.
    /// </summary>
    private async Task<Socket?> AdmitAsync(Socket client, HostName host, int port, string? method, string? path, Action<string> onDigest)
    {
        if (!Volatile.Read(ref _allowlist).IsAllowed(host, port))
        {
            await DenyAsync(client, 403, "Forbidden", host.Name, port, "not-allowlisted").ConfigureAwait(false);
            return null;
        }

        // The allowlist is the floor. Only a destination on it reaches the decider, which can tighten and never widen.
        var verdict = await _decider.EvaluateAsync(_agentId, host.Name, port, method, path, null, _stop.Token).ConfigureAwait(false);
        if (!verdict.Allowed)
        {
            await _auditor.DenyAsync(_agentId, host.Name, port, verdict.Reason, verdict.Digest).ConfigureAwait(false);
            await RespondAsync(client, 403, "Forbidden").ConfigureAwait(false);
            return null;
        }

        onDigest(verdict.Digest);

        IReadOnlyList<IPAddress> addresses;
        if (host.Address is { } literal)
        {
            addresses = [literal];
        }
        else
        {
            using var resolveCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            resolveCts.CancelAfter(_options.ConnectTimeout);
            try
            {
                addresses = await _resolver.ResolveAsync(host.Name, resolveCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                addresses = [];
            }
        }

        if (addresses.Count == 0)
        {
            await DenyAsync(client, 502, "Bad Gateway", host.Name, port, "resolve-failed").ConfigureAwait(false);
            return null;
        }

        // Any forbidden answer refuses the whole name. A mixed answer is how rebinding and split-horizon tricks start.
        // The host's own addresses are refused too: a public IP of this server would reach host-bound services.
        if (addresses.Any(a => AddressGuard.IsForbidden(a) || _localAddresses.IsLocal(a)))
        {
            await DenyAsync(client, 403, "Forbidden", host.Name, port, "forbidden-address").ConfigureAwait(false);
            return null;
        }

        foreach (var address in addresses)
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            connectCts.CancelAfter(_options.ConnectTimeout);
            try
            {
                var upstream = await _connector.ConnectAsync(new IPEndPoint(address, port), connectCts.Token).ConfigureAwait(false);
                if (!Track(upstream))
                {
                    CloseNow(upstream);
                    return null;
                }

                return upstream;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !_stop.IsCancellationRequested)
            {
                // Try the next address from the same, already checked, answer.
            }
        }

        await DenyAsync(client, 502, "Bad Gateway", host.Name, port, "connect-failed").ConfigureAwait(false);
        return null;
    }

    private async Task DenyAsync(Socket client, int status, string reason, string host, int port, string why)
    {
        await _auditor.DenyAsync(_agentId, host, port, why).ConfigureAwait(false);
        await RespondAsync(client, status, reason).ConfigureAwait(false);
    }

    private static async Task RespondAsync(Socket client, int status, string reason)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await SendAllAsync(client, bytes, cts.Token).ConfigureAwait(false);
            await LingerAsync(client).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // The client is gone; nothing more to tell it.
        }
    }

    /// <summary>
    /// Closes the sending side and drains what the client still has in flight, bounded in bytes and time. Closing a
    /// socket that holds unread data makes Windows send a reset that can discard the reply already written, so the
    /// client would see an empty answer instead of the error status.
    /// </summary>
    private static async Task LingerAsync(Socket client)
    {
        client.Shutdown(SocketShutdown.Send);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        var buffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            var drained = 0;
            while (drained < 64 * 1024)
            {
                var n = await client.ReceiveAsync(buffer, SocketFlags.None, cts.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    return;
                }

                drained += n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task RelayAsync(Socket client, Socket upstream, bool closeAllOnUpstreamEof, long? clientBodyLimit, string host, int port)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var idleMs = (long)_options.IdleTimeout.TotalMilliseconds;
        var last = Environment.TickCount64;

        async Task Pump(Socket from, Socket to, bool fromUpstream)
        {
            var buf = ArrayPool<byte>.Shared.Rent(16 * 1024);
            long? remaining = fromUpstream ? null : clientBodyLimit;
            try
            {
                while (true)
                {
                    var want = remaining is { } r ? (int)Math.Min(Math.Max(r, 1), buf.Length) : buf.Length;
                    var n = await from.ReceiveAsync(buf.AsMemory(0, want), SocketFlags.None, cts.Token).ConfigureAwait(false);
                    if (n == 0)
                    {
                        break;
                    }

                    if (remaining is 0)
                    {
                        // The declared body is complete and the client sent more: a pipelined request. Drop the connection.
                        await _auditor.DenyAsync(_agentId, host, port, "pipelined-request").ConfigureAwait(false);
                        await cts.CancelAsync().ConfigureAwait(false);
                        return;
                    }

                    remaining -= n;

                    Volatile.Write(ref last, Environment.TickCount64);
                    await SendAllAsync(to, buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                    Volatile.Write(ref last, Environment.TickCount64);
                }

                if (fromUpstream && closeAllOnUpstreamEof)
                {
                    await cts.CancelAsync().ConfigureAwait(false);
                }
                else
                {
                    try
                    {
                        to.Shutdown(SocketShutdown.Send);
                    }
                    catch (Exception ex) when (IsExpected(ex))
                    {
                    }
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        async Task Watchdog()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(10, idleMs / 4)), cts.Token).ConfigureAwait(false);
                    if (Environment.TickCount64 - Volatile.Read(ref last) > idleMs)
                    {
                        await cts.CancelAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        var watchdog = Watchdog();
        await Task.WhenAll(Pump(client, upstream, false), Pump(upstream, client, true)).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        await watchdog.ConfigureAwait(false);
        CloseNow(upstream);
    }

    private static async Task SendAllAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        while (!data.IsEmpty)
        {
            var sent = await socket.SendAsync(data, SocketFlags.None, ct).ConfigureAwait(false);
            data = data[sent..];
        }
    }

    private bool RegisterFlow(Socket client, Socket upstream, HostName host, int port)
    {
        _flows[client] = new Flow(host, port, upstream);

        // An allowlist update between the admit check and now would have missed this connection; check again.
        if (Volatile.Read(ref _allowlist).IsAllowed(host, port))
        {
            return true;
        }

        CloseNow(upstream);
        return false;
    }

    private static bool HasControl(string text) => text.Any(c => c < 0x20 && c != '\t' || c == 0x7f);

    private sealed record Flow(HostName Host, int Port, Socket Upstream);

    private bool Track(Socket socket)
    {
        _open[socket] = 0;
        if (!IsStopped)
        {
            return true;
        }

        // Stop ran between the accept and now; make sure this socket is closed too.
        CloseNow(socket);
        return false;
    }

    private void Release(Socket socket)
    {
        _open.TryRemove(socket, out _);
        _flows.TryRemove(socket, out _);
        CloseNow(socket);
    }

    private static void CloseNow(Socket socket)
    {
        try
        {
            socket.Close(0);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is SocketException or IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException;
}

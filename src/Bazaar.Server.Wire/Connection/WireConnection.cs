using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.SchemaIdentity;
using Bazaar.Server.Wire.Sync;
using Bazaar.Wire.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// One socket from upgrade to close (doc 02, Connection and handshake, Heartbeats, Backpressure): hello and
/// welcome, authentication, a request loop with in-flight and rate limits, a bounded outbound queue, heartbeats
/// and credential expiry. Payloads are never logged.
/// </summary>
internal sealed partial class WireConnection : Bazaar.Server.Wire.Connection.IWireConnection, IDisposable
{
    private const int _serverMinor = 0;
    private const int _serverMajor = 1;
    private const int _heartbeatCloseCode = 1001;
    private const int _serverFaultCloseCode = 1011;

    private readonly Bazaar.Wire.Abstractions.IWireConnection _transport;
    private readonly WireAuthResult? _preauthenticated;
    private readonly bool _codecFixed;
    private readonly IReadOnlyList<WireOffer> _offers;
    private readonly string? _headerCredential;
    private readonly WireOptions _options;
    private readonly IReadOnlyList<IWireCodec> _codecs;
    private readonly IConnectionAuthenticator _authenticator;
    private readonly WireConnectionRegistry _registry;
    private readonly IdempotentRequestExecutor _idempotency;
    private readonly IReadOnlyDictionary<string, IWireRequestHandler> _handlers;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly SubscriptionEngine? _subscriptions;
    private readonly ISchemaIdentityProvider? _schemaIdentity;

    // _cts stops this connection's own work (heartbeat, requests). _abort is the only token a pending receive sees:
    // cancelling a WebSocket receive aborts the socket, so it fires only to give up on a peer that will not finish the close handshake.
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationTokenSource _abort = new();
    private readonly TaskCompletionSource _closeRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Not a bounded channel because the bound is on bytes and frames together: TryWrite below counts both, so this queue cannot grow
    // past the hard limits (see ArchitectureRules, "CreateUnbounded" exceptions).
    private readonly Channel<Outbound> _outbound = Channel.CreateUnbounded<Outbound>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Task, byte> _requests = new();
    private readonly object _closeLock = new();

    private readonly record struct Outbound(byte[] Data, bool IsEvent);

    private IWireCodec _codec;
    private int _version = _serverMajor;
    private (int Code, string Reason)? _closeRequest;
    private volatile bool _closing;
    private int _pendingEvents;
    private long _queuedBytes;
    private int _queuedFrames;
    private int _inflight;
    private long _lastActivityTicks;
    private DateTimeOffset? _expiresAt;
    private double _tokens;
    private long _tokensTicks;
    private int _limitedInARow;

    public WireConnection(
        Bazaar.Wire.Abstractions.IWireConnection transport,
        WireAuthResult? preauthenticated,
        string? headerCredential,
        IReadOnlyList<WireOffer> offers,
        WireOptions options,
        IReadOnlyList<IWireCodec> codecs,
        IConnectionAuthenticator authenticator,
        WireConnectionRegistry registry,
        IdempotentRequestExecutor idempotency,
        IReadOnlyDictionary<string, IWireRequestHandler> handlers,
        TimeProvider time,
        ILogger log,
        SubscriptionEngine? subscriptions = null,
        ISchemaIdentityProvider? schemaIdentity = null)
    {
        _schemaIdentity = schemaIdentity;
        _transport = transport;
        _preauthenticated = preauthenticated;
        _offers = offers;
        _subscriptions = subscriptions;
        _headerCredential = headerCredential;
        _options = options;
        _codecs = codecs;
        _codec = codecs.FirstOrDefault(c => string.Equals(c.Name, transport.Profile.Codec, StringComparison.Ordinal)) ?? codecs[0];
        // Mode A (doc 90 section 4.2): a codec named in the transport handshake is final. Only a WebSocket that named none leaves it to hello.
        _codecFixed = transport is not IFramedWireConnection framed || framed.CodecChosenAtConnect;
        if (transport is IFramedWireConnection typed)
        {
            typed.BinaryFrames = _codec.IsBinary;
            typed.MaxFrameBytes = options.MaxFrameBytes;
        }
        _authenticator = authenticator;
        _registry = registry;
        _idempotency = idempotency;
        _handlers = handlers;
        _time = time;
        _log = log;
        _tokens = options.RequestBurst;
        _tokensTicks = time.GetUtcNow().UtcTicks;
    }

    public Guid ConnectionId { get; } = Guid.NewGuid();

    public PrincipalRef Principal { get; private set; } = new(Guid.Empty, "none");

    public string DeviceId { get; private set; } = string.Empty;

    public string DeviceClass { get; private set; } = string.Empty;

    public IWireCodec Codec => _codec;

    public IReadOnlyList<StreamCursor> HelloCursors { get; private set; } = [];

    public CancellationToken Closed => _cts.Token;

    /// <inheritdoc />
    public ISubscriptionSession? Subscriptions { get; private set; }

    public bool TryEnqueueEvent(Envelope envelope)
    {
        if (_cts.IsCancellationRequested || _closing) return false;
        if (Interlocked.Increment(ref _pendingEvents) > _options.OutboundQueueMax)
        {
            Interlocked.Decrement(ref _pendingEvents);
            return false;
        }

        // Events stop at the byte budget; the room above it is for replies and control frames, so a lagged marker still gets through.
        var data = EncodeFrame(envelope);
        if (Volatile.Read(ref _queuedBytes) + data.Length > EventByteBudget
            || !TryWrite(new Outbound(data, IsEvent: true)))
        {
            Interlocked.Decrement(ref _pendingEvents);
            return false;
        }

        return true;
    }

    /// <inheritdoc />
    public int QueuedFrames => Volatile.Read(ref _queuedFrames);

    /// <inheritdoc />
    public long QueuedBytes => Volatile.Read(ref _queuedBytes);

    private long EventByteBudget => Math.Max(1, _options.OutboundQueueMaxKib) * 1024L;

    /// <summary>Events stop at the budget and everything stops at twice it, which is where a reader that never drains is closed.</summary>
    private long HardByteLimit => EventByteBudget * 2;

    private int HardFrameLimit => _options.OutboundQueueMax + 1024;

    private bool TryWrite(Outbound item)
    {
        if (Interlocked.Increment(ref _queuedFrames) > HardFrameLimit
            || Interlocked.Add(ref _queuedBytes, item.Data.Length) > HardByteLimit)
        {
            Interlocked.Decrement(ref _queuedFrames);
            Interlocked.Add(ref _queuedBytes, -item.Data.Length);
            // A reader that lets replies and control frames pile up past the cap is closed with a typed reason, not buffered forever.
            _ = CloseAsync(WireCloseCodes.SlowReader, "slow reader").AsTask();
            return false;
        }

        if (!_outbound.Writer.TryWrite(item))
        {
            Interlocked.Decrement(ref _queuedFrames);
            Interlocked.Add(ref _queuedBytes, -item.Data.Length);
            return false;
        }

        return true;
    }

    public bool TryEnqueueLagged(Lagged lagged) =>
        Enqueue(Frame(WireTypes.Lagged, EnvelopeKind.Event, null, lagged.S, null, _codec.EncodePayload(lagged)));

    public ValueTask CloseAsync(int closeCode, string reason)
    {
        lock (_closeLock)
        {
            _closeRequest ??= (closeCode, reason);
            _closing = true;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _closeRequested.TrySetResult();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        _cts.Dispose();
        _abort.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Wire connection {ConnectionId} failed.")]
    private static partial void LogConnectionFailed(ILogger log, Exception ex, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wire authentication failed: {Reason}")]
    private static partial void LogAuthFailed(ILogger log, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request {Type} failed on {ConnectionId}.")]
    private static partial void LogRequestFailed(ILogger log, Exception ex, string type, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Handler for {Type} failed.")]
    private static partial void LogHandlerFailed(ILogger log, Exception ex, string type);

    /// <summary>Runs the connection until it ends. Never throws for socket faults.</summary>
    public async Task RunAsync(CancellationToken requestAborted)
    {
        using var abortReg = requestAborted.Register(() =>
        {
            _ = CloseAsync(_serverFaultCloseCode, "aborted").AsTask();
            _abort.Cancel();
        });
        var sender = Task.CompletedTask;
        var receive = Task.CompletedTask;
        try
        {
            if (!await HandshakeAsync().ConfigureAwait(false))
            {
                return;
            }

            sender = Task.Run(() => SendLoopAsync(), CancellationToken.None);
            var heartbeat = Task.Run(() => HeartbeatLoopAsync(_cts.Token), CancellationToken.None);
            receive = ReceiveLoopAsync(_abort.Token);
            await Task.WhenAny(receive, _closeRequested.Task).ConfigureAwait(false);
            await CloseAsync(1000, "closed").ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFault(ex))
        {
            await CloseAsync(_serverFaultCloseCode, "socket fault").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogConnectionFailed(_log, ex, ConnectionId);
            await CloseAsync(_serverFaultCloseCode, "internal").ConfigureAwait(false);
        }
        finally
        {
            _registry.Remove(this);
            Subscriptions?.Dispose();
            _outbound.Writer.TryComplete();
            await DrainAsync(sender).ConfigureAwait(false);
            await FinalCloseAsync(receive).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- handshake

    private async Task<bool> HandshakeAsync()
    {
        using var helloTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(_options.HelloTimeoutS), _time);
        using var helloCts = CancellationTokenSource.CreateLinkedTokenSource(helloTimeout.Token, _abort.Token);

        Envelope hello;
        Hello body;
        var pending = ReceiveFrameAsync(_abort.Token);
        var timedOut = Task.Delay(Timeout.InfiniteTimeSpan, helloTimeout.Token);
        try
        {
            if (await Task.WhenAny(pending, timedOut).ConfigureAwait(false) != pending)
            {
                await CloseDirectAsync(WireCloseCodes.HelloTimeout, "hello timeout").ConfigureAwait(false);
                await AwaitPeerAsync(pending).ConfigureAwait(false);
                return false;
            }

            var frame = await pending.ConfigureAwait(false);
            if (frame is null) return false;
            hello = _codec.Decode(frame.Value.Span);
            if (hello.T != WireTypes.Hello || hello.K != EnvelopeKind.Request) throw new WireFormatException("First frame must be hello.");
            body = _codec.DecodePayload<Hello>(hello);
            if (string.IsNullOrWhiteSpace(body.DeviceId) || body.DeviceId.Length > 128) throw new WireFormatException("Bad device id.");
        }
        catch (WireFormatException)
        {
            await CloseDirectAsync(WireCloseCodes.BadFrame, "bad frame").ConfigureAwait(false);
            return false;
        }

        // Version and codec first, so an old client learns it must upgrade whatever its credential.
        var serverMin = _options.PreviousMajorSupported ? _serverMajor - 1 : _serverMajor;
        var chosen = Math.Min(body.VersionMax, _serverMajor);
        // A hello with no codec list (a missing JSON field deserialises to null) offers none, so it takes the upgrade path.
        var offeredCodecs = body.Codecs ?? [];
        var codec = _codecFixed ? _codec : _codecs.FirstOrDefault(c => offeredCodecs.Contains(c.Name, StringComparer.Ordinal));
        if (chosen < Math.Max(body.VersionMin, serverMin) || codec is null)
        {
            var upgrade = new Welcome(
                _serverMajor, _serverMinor, _codec.Name, Guid.Empty, _time.GetUtcNow(), _options.HeartbeatIntervalS,
                _options.HeartbeatTimeoutS, Limits(), [], 0, true, _options.MinimumBuild,
                PreviousMajorSupported: _options.PreviousMajorSupported);
            await SendDirectAsync(Frame(WireTypes.Welcome, EnvelopeKind.Response, hello.Id, null, _time.GetUtcNow(), _codec.EncodePayload(upgrade))).ConfigureAwait(false);
            await CloseDirectAsync(WireCloseCodes.UpgradeRequired, "upgrade required").ConfigureAwait(false);
            return false;
        }

        _version = chosen;
        _codec = codec;
        if (_transport is IFramedWireConnection framedTransport) framedTransport.BinaryFrames = _codec.IsBinary;

        AuthResult auth;
        try
        {
            var credential = !string.IsNullOrEmpty(body.Credential) ? body.Credential : _headerCredential;
            auth = _preauthenticated is not null
                ? FromTransport(_preauthenticated)
                : await _authenticator.AuthenticateAsync(
                string.IsNullOrEmpty(credential) ? null : new HelloCredential(credential),
                new DeviceInfo(body.DeviceId, body.DeviceClass, body.ClientBuild),
                helloCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (helloTimeout.IsCancellationRequested)
        {
            await CloseDirectAsync(WireCloseCodes.HelloTimeout, "hello timeout").ConfigureAwait(false);
            return false;
        }

        if (!auth.Ok || auth.Principal is null)
        {
            LogAuthFailed(_log, auth.Reason ?? "unspecified");
            await CloseDirectAsync(WireCloseCodes.AuthFailed, "authentication failed").ConfigureAwait(false);
            return false;
        }

        Principal = auth.Principal;
        DeviceId = auth.DeviceId ?? body.DeviceId;
        DeviceClass = body.DeviceClass;
        HelloCursors = body.Cursors ?? [];
        _expiresAt = auth.ExpiresAt;
        if (_expiresAt is { } exp && exp <= _time.GetUtcNow())
        {
            await CloseDirectAsync(WireCloseCodes.AuthFailed, "credential expired").ConfigureAwait(false);
            return false;
        }

        Touch();
        foreach (var evicted in _registry.Add(this, _options.MaxSocketsPerDevice))
        {
            await evicted.CloseAsync(1008, "superseded by a newer socket").ConfigureAwait(false);
        }

        // The codec is final now, so the subscription frames it writes match what the client negotiated.
        Subscriptions = _subscriptions?.CreateSession(Principal.Id, Principal.GcKind(), _codec, new EventOutbound(this));

        // Doc 04 "Schema identity": null (unknown, fail closed for a client updater) when no provider is registered or the history is unreadable.
        var schemaVersion = _schemaIdentity is null ? null : await _schemaIdentity.GetAsync(helloCts.Token).ConfigureAwait(false);
        var welcome = new Welcome(
            _version, _serverMinor, _codec.Name, Principal.Id, _time.GetUtcNow(), _options.HeartbeatIntervalS,
            _options.HeartbeatTimeoutS, Limits(), Capabilities(), 0, null, null,
            SchemaVersion: schemaVersion, PreviousMajorSupported: _options.PreviousMajorSupported, Offers: _offers,
            OfferHash: body.Transports is null ? null : WireNegotiator.OfferHash(body.Transports, offeredCodecs));
        await SendDirectAsync(Frame(WireTypes.Welcome, EnvelopeKind.Response, hello.Id, null, _time.GetUtcNow(), _codec.EncodePayload(welcome))).ConfigureAwait(false);
        return true;
    }

    // Doc 90 section 4.3: the flags name every enabled transport and codec; Offers carries the same with endpoints.
    private string[] Capabilities() =>
    [
        .. _options.Capabilities,
        "transports:" + string.Join(',', _offers.Select(o => o.Transport).Distinct(StringComparer.Ordinal)),
        "codecs:" + string.Join(',', _codecs.Select(c => c.Name)),
    ];

    private static bool IsTransportFault(Exception ex) =>
        ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException;

    /// <summary>The transport already checked the credential; its subject is the principal as <see cref="TransportPrincipal"/> wrote it.</summary>
    private static AuthResult FromTransport(WireAuthResult auth) =>
        auth.Ok && TransportPrincipal.TryParse(auth.Subject, out var principal)
            ? AuthResult.Success(principal, auth.DeviceId, auth.ExpiresAt)
            : AuthResult.Fail(auth.Reason ?? "transport credential refused");

    private WireLimits Limits() => new(_options.MaxFrameBytes, _options.InflightRequestsMax, _options.ReplayPageSize);

    // ---------------------------------------------------------------- receive

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Memory<byte>? frame;
            try
            {
                frame = await ReceiveFrameAsync(ct).ConfigureAwait(false);
            }
            catch (WireFormatException)
            {
                await CloseAsync(WireCloseCodes.BadFrame, "bad frame").ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsTransportFault(ex))
            {
                return;
            }

            if (frame is null) return;
            Touch();

            Envelope envelope;
            try
            {
                envelope = _codec.Decode(frame.Value.Span);
            }
            catch (WireFormatException)
            {
                await CloseAsync(WireCloseCodes.BadFrame, "bad frame").ConfigureAwait(false);
                return;
            }

            if (envelope.K == EnvelopeKind.Request)
            {
                await AcceptRequestAsync(envelope).ConfigureAwait(false);
            }

            // Events, responses and errors from a client (such as pong) only prove liveness.
        }
    }

    private async ValueTask AcceptRequestAsync(Envelope request)
    {
        if (string.IsNullOrEmpty(request.Id) || request.Id.Length > 128)
        {
            Reply(request, WireReply.Fail(WireErrorCodes.BadRequest, "A request needs an id of at most 128 characters."));
            return;
        }

        if (!TakeToken())
        {
            await LimitedAsync(request, 1000 / Math.Max(1, _options.RequestsPerSecond)).ConfigureAwait(false);
            return;
        }

        if (Interlocked.Increment(ref _inflight) > _options.InflightRequestsMax)
        {
            Interlocked.Decrement(ref _inflight);
            await LimitedAsync(request, 100).ConfigureAwait(false);
            return;
        }

        _limitedInARow = 0;
        var task = Task.Run(async () =>
        {
            try
            {
                var reply = await _idempotency.ExecuteAsync(Principal.Id, DeviceId, request.Id, token => RunHandlerAsync(request, token), _cts.Token).ConfigureAwait(false);
                Reply(request, reply);
                if (reply.IsOk && reply.AfterReply is { } afterReply)
                {
                    // Fire and forget: a subscription replays on its own tasks, and its failures are logged there.
                    _ = RunAfterReplyAsync(afterReply);
                }
            }
            catch (OperationCanceledException)
            {
                // Connection closed; the client retries with the same id.
            }
            catch (Exception ex)
            {
                LogRequestFailed(_log, ex, request.T, ConnectionId);
                Reply(request, WireReply.Fail(WireErrorCodes.Internal));
            }
            finally
            {
                Interlocked.Decrement(ref _inflight);
            }
        }, CancellationToken.None);
        _requests[task] = 0;
        _ = task.ContinueWith(t => _requests.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async ValueTask<WireReply> RunHandlerAsync(Envelope request, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(request.T, out var handler))
        {
            return WireReply.Fail(WireErrorCodes.Unsupported, $"Unknown request '{request.T}'.");
        }

        try
        {
            return await handler.HandleAsync(new WireRequestContext(this, request), ct).ConfigureAwait(false);
        }
        catch (WireFormatException)
        {
            return WireReply.Fail(WireErrorCodes.BadRequest, "The payload does not match the request type.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogHandlerFailed(_log, ex, request.T);
            return WireReply.Fail(WireErrorCodes.Internal);
        }
    }

    private async ValueTask LimitedAsync(Envelope request, int retryAfterMs)
    {
        Reply(request, WireReply.Fail(WireErrorCodes.RateLimited, "Too many requests.", retryAfterMs));
        if (++_limitedInARow >= _options.RateLimitCloseAfter)
        {
            await CloseAsync(WireCloseCodes.RateLimited, "rate limited").ConfigureAwait(false);
        }
    }

    private bool TakeToken()
    {
        var now = _time.GetUtcNow().UtcTicks;
        var seconds = (now - _tokensTicks) / (double)TimeSpan.TicksPerSecond;
        _tokensTicks = now;
        _tokens = Math.Min(_options.RequestBurst, _tokens + (seconds * _options.RequestsPerSecond));
        if (_tokens < 1) return false;
        _tokens -= 1;
        return true;
    }

    /// <summary>Reads one frame. Null when the peer closed. Throws <see cref="WireFormatException"/> for oversize or wrong-type frames.</summary>
    private async Task<Memory<byte>?> ReceiveFrameAsync(CancellationToken ct)
    {
        var received = await _transport.ReceiveAsync(ct).ConfigureAwait(false);
        if (received.IsClosed) return null;
        if (received.Frame.Length > _options.MaxFrameBytes) throw new WireFormatException("Frame is too large.");
        return received.Frame.ToArray();
    }

    // ---------------------------------------------------------------- send

    private async Task RunAfterReplyAsync(Func<Task> afterReply)
    {
        try
        {
            await afterReply().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The connection closed while the subscription started; nothing is owed to a closed socket.
        }
        catch (Exception ex)
        {
            LogHandlerFailed(_log, ex, "after-reply");
        }
    }

    /// <summary>Adapts the connection's event queue to the subscription engine's <see cref="IConnectionOutbound"/>.</summary>
    private sealed class EventOutbound(WireConnection connection) : IConnectionOutbound
    {
        private static readonly TimeSpan _roomPoll = TimeSpan.FromMilliseconds(5);

        public bool TryEnqueue(in Envelope envelope) => connection.TryEnqueueEvent(envelope);

        public async ValueTask EnqueueAsync(Envelope envelope, CancellationToken ct)
        {
            // Replay waits for room in the queue; live delivery never reaches here (it uses TryEnqueue).
            while (!connection.TryEnqueueEvent(envelope))
            {
                if (connection._closing || connection.Closed.IsCancellationRequested)
                    throw new OperationCanceledException("The connection closed before replay could be queued.");
                await Task.Delay(_roomPoll, ct).ConfigureAwait(false);
            }
        }

        public void EnqueueControl(Envelope envelope) => connection.Enqueue(envelope);
    }

    private void Reply(Envelope request, WireReply reply)
    {
        var frame = reply.IsOk
            ? Frame(request.T, EnvelopeKind.Response, request.Id, request.S, _time.GetUtcNow(), reply.Payload)
            : Frame(request.T, EnvelopeKind.Error, request.Id, request.S, _time.GetUtcNow(), _codec.EncodePayload(reply.Error!));
        Enqueue(frame);
    }

    private Envelope Frame(string type, EnvelopeKind kind, string? re, string? stream, DateTimeOffset? ts, ReadOnlyMemory<byte> payload) =>
        new(_version, type, kind, null, re, stream, null, ts, payload);

    private bool Enqueue(Envelope envelope) =>
        !_closing && TryWrite(new Outbound(EncodeFrame(envelope), IsEvent: false));

    private byte[] EncodeFrame(in Envelope envelope)
    {
        var writer = new ArrayBufferWriter<byte>();
        _codec.Encode(envelope, writer);
        return writer.WrittenSpan.ToArray();
    }

    private async Task SendLoopAsync()
    {
        try
        {
            await foreach (var item in _outbound.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (item.IsEvent) Interlocked.Decrement(ref _pendingEvents);
                Interlocked.Decrement(ref _queuedFrames);
                Interlocked.Add(ref _queuedBytes, -item.Data.Length);
                await _transport.SendAsync(item.Data, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsTransportFault(ex) || ex is InvalidOperationException)
        {
            await CloseAsync(_serverFaultCloseCode, "send failed").ConfigureAwait(false);
        }
    }

    private async Task SendDirectAsync(Envelope envelope)
    {
        var writer = new ArrayBufferWriter<byte>();
        _codec.Encode(envelope, writer);
        await _transport.SendAsync(writer.WrittenMemory, CancellationToken.None).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- heartbeat, expiry

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        var tick = TimeSpan.FromSeconds(Math.Min(1, _options.HeartbeatIntervalS));
        var interval = TimeSpan.FromSeconds(_options.HeartbeatIntervalS);
        var timeout = TimeSpan.FromSeconds(_options.HeartbeatTimeoutS);
        var lastPing = _time.GetUtcNow();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(tick, _time, ct).ConfigureAwait(false);
                var now = _time.GetUtcNow();
                if (_expiresAt is { } exp && exp <= now)
                {
                    await CloseAsync(WireCloseCodes.AuthFailed, "credential expired").ConfigureAwait(false);
                    return;
                }

                if (now - new DateTimeOffset(Interlocked.Read(ref _lastActivityTicks), TimeSpan.Zero) >= timeout)
                {
                    await CloseAsync(_heartbeatCloseCode, "heartbeat timeout").ConfigureAwait(false);
                    return;
                }

                if (now - lastPing >= interval)
                {
                    lastPing = now;
                    Enqueue(Frame(WireTypes.Ping, EnvelopeKind.Event, null, null, now, _codec.EncodePayload(new Ping(null))));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Touch() => Interlocked.Exchange(ref _lastActivityTicks, _time.GetUtcNow().UtcTicks);

    // ---------------------------------------------------------------- close

    private async Task DrainAsync(Task sender)
    {
        foreach (var pending in _requests.Keys.ToArray())
        {
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
            }
        }

        try
        {
            await sender.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
        }
    }

    private async Task FinalCloseAsync(Task pendingReceive)
    {
        (int Code, string Reason) close;
        lock (_closeLock)
        {
            close = _closeRequest ?? (1000, "closed");
        }

        await CloseDirectAsync(close.Code, close.Reason).ConfigureAwait(false);
        await AwaitPeerAsync(pendingReceive).ConfigureAwait(false);
    }

    /// <summary>Waits a moment for the peer to answer our close frame; a peer that does not is dropped.</summary>
    private async Task AwaitPeerAsync(Task pendingReceive)
    {
        try
        {
            await pendingReceive.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
            _abort.Cancel();
        }
        catch (Exception ex) when (IsTransportFault(ex))
        {
            return;
        }

        try
        {
            await pendingReceive.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFault(ex) || ex is TimeoutException)
        {
        }
    }

    private async Task CloseDirectAsync(int code, string reason)
    {
        if (_transport is not ICloseableWireConnection closeable) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await closeable.CloseAsync(code, reason, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFault(ex))
        {
        }
    }
}

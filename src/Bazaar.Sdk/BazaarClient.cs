using System.Buffers;
using System.Threading.Channels;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Sdk.Transport;

namespace Bazaar.Sdk;

/// <summary>
/// A thin typed client for the Bazaar wire protocol (docs/design/02-wire-protocol-and-sync.md). It does the handshake, matches answers
/// to requests, hands out server events and answers nothing else for you: no reconnect, no cursors, no replay. A caller that needs those
/// keeps its own cursors and calls <see cref="SubscribeAsync"/> again after a drop. It depends on <c>Bazaar.Contracts</c> only.
/// </summary>
public sealed class BazaarClient : IAsyncDisposable
{
    private readonly ISdkConnection _connection;
    private readonly IWireCodec _codec;
    private readonly BazaarClientOptions _options;
    private readonly Channel<BazaarEvent> _events = Channel.CreateUnbounded<BazaarEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _gate = new();
    private readonly Dictionary<string, TaskCompletionSource<Envelope>> _pending = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly string _idPrefix = Guid.NewGuid().ToString("N")[..8];
    private readonly Task _readLoop;
    private readonly Task _heartbeat;
    private long _nextId;
    private int _disposed;
    private DateTimeOffset _lastFrame;

    private BazaarClient(ISdkConnection connection, BazaarClientOptions options, Welcome welcome)
    {
        _connection = connection;
        _options = options;
        _codec = options.Codec;
        Welcome = welcome;
        _lastFrame = options.TimeProvider.GetUtcNow();
        _readLoop = Task.Run(ReadLoopAsync);
        _heartbeat = Task.Run(HeartbeatAsync);
    }

    /// <summary>The server's answer to the handshake: limits, capabilities and the authenticated principal.</summary>
    public Welcome Welcome { get; }

    /// <summary>The authenticated principal.</summary>
    public Guid PrincipalId => Welcome.PrincipalId;

    /// <summary>The WebSocket close code once the connection has ended; null while it is open or when it ended without one.</summary>
    public int? CloseCode { get; private set; }

    /// <summary>Completes when the connection has ended, for any reason.</summary>
    public Task Completion => _readLoop;

    /// <summary>Server events in arrival order. One reader only. The sequence ends when the connection does.</summary>
    public IAsyncEnumerable<BazaarEvent> Events => _events.Reader.ReadAllAsync();

    /// <summary>Opens a WebSocket to <paramref name="endpoint"/> and runs the handshake.</summary>
    /// <exception cref="BazaarUpgradeRequiredException">The server shares no protocol version with this client.</exception>
    /// <exception cref="BazaarConnectionException">The server closed the connection during the handshake.</exception>
    public static Task<BazaarClient> ConnectAsync(Uri endpoint, BazaarClientOptions options, CancellationToken cancellationToken = default) =>
        ConnectAsync(new WebSocketSdkTransport(endpoint), options, cancellationToken);

    /// <summary>Opens a connection on <paramref name="transport"/> and runs the handshake. Tests pass a fake transport here.</summary>
    /// <exception cref="BazaarUpgradeRequiredException">The server shares no protocol version with this client.</exception>
    /// <exception cref="BazaarConnectionException">The server closed the connection during the handshake.</exception>
    public static async Task<BazaarClient> ConnectAsync(ISdkTransport transport, BazaarClientOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);

        var connection = await transport.ConnectAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (options.HandshakeTimeout != Timeout.InfiniteTimeSpan) timeout.CancelAfter(options.HandshakeTimeout);

            var hello = new Hello(options.ProtocolMajor, options.ProtocolMajor, options.ProtocolMinor, [options.Codec.Name],
                options.DeviceId, options.DeviceClass, options.ClientBuild, options.Credential, null);
            await connection.SendAsync(
                Frame(options.Codec, new Envelope(options.ProtocolMajor, WireTypes.Hello, EnvelopeKind.Request, null, null, null, null, null, options.Codec.EncodePayload(hello))),
                timeout.Token).ConfigureAwait(false);

            var first = await connection.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            if (first.IsClosed) throw new BazaarConnectionException("The server closed the connection during the handshake.", NullIfZero(first.CloseCode));

            var envelope = options.Codec.Decode(first.Frame.Span);
            if (envelope.T != WireTypes.Welcome) throw new WireFormatException("Expected welcome.");

            var welcome = options.Codec.DecodePayload<Welcome>(envelope);
            if (welcome.UpgradeRequired == true) throw new BazaarUpgradeRequiredException(welcome.MinimumBuild);

            return new BazaarClient(connection, options, welcome);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Lists the GCs the principal belongs to (<c>gc.list</c>).</summary>
    public Task<GcListReply> ListGcsAsync(int limit = 50, bool includeThinking = false, CancellationToken cancellationToken = default) =>
        RequestAsync<GcListRequest, GcListReply>(WireTypes.GcList, new GcListRequest(limit, includeThinking), null, cancellationToken);

    /// <summary>Posts a message to a GC (<c>gc.send</c>). The request id is the idempotency key, so a retry of this call does not post twice.</summary>
    public Task<GcSendResult> SendMessageAsync(Guid gcId, string text, IReadOnlyList<Guid>? mentions = null, long? replyToN = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return RequestAsync<GcSend, GcSendResult>(WireTypes.GcSend, new GcSend(gcId, text, mentions, replyToN), WireStreams.Gc(gcId), cancellationToken);
    }

    /// <summary>Edits one of the principal's messages (<c>gc.edit</c>).</summary>
    public Task EditMessageAsync(Guid gcId, Guid messageId, string text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return SendAsync(WireTypes.GcEdit, new GcEdit(gcId, messageId, text), WireStreams.Gc(gcId), cancellationToken);
    }

    /// <summary>Reads a page of history before sequence <paramref name="before"/> (<c>gc.history</c>).</summary>
    public Task<GcPage> GetHistoryAsync(Guid gcId, long before, int limit = 50, CancellationToken cancellationToken = default) =>
        RequestAsync<GcHistory, GcPage>(WireTypes.GcHistory, new GcHistory(gcId, before, limit), WireStreams.Gc(gcId), cancellationToken);

    /// <summary>Marks a GC read up to sequence <paramref name="upToN"/> (<c>gc.read</c>).</summary>
    public Task MarkReadAsync(Guid gcId, long upToN, CancellationToken cancellationToken = default) =>
        SendAsync(WireTypes.GcRead, new GcRead(gcId, upToN), WireStreams.Gc(gcId), cancellationToken);

    /// <summary>Subscribes to streams from the given cursors. Replay and live events arrive on <see cref="Events"/>.</summary>
    public Task<SubscribeResult> SubscribeAsync(IEnumerable<StreamCursor> streams, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(streams);
        return RequestAsync<Subscribe, SubscribeResult>(WireTypes.Subscribe, new Subscribe([.. streams]), null, cancellationToken);
    }

    /// <summary>Subscribes to one GC from the start (cursor 0, 0).</summary>
    public Task<SubscribeResult> SubscribeToGcAsync(Guid gcId, long after = 0, long editAfter = 0, CancellationToken cancellationToken = default) =>
        SubscribeAsync([new StreamCursor(WireStreams.Gc(gcId), after, editAfter)], cancellationToken);

    /// <summary>Stops delivery on the named streams.</summary>
    public Task UnsubscribeAsync(IEnumerable<string> streams, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(streams);
        return SendAsync(WireTypes.Unsubscribe, new Unsubscribe([.. streams]), null, cancellationToken);
    }

    /// <summary>
    /// Sends any request type and decodes the answer. This is the escape hatch for message types this class has no method for;
    /// <typeparamref name="TRequest"/> and <typeparamref name="TResponse"/> must be registered wire payloads in <c>Bazaar.Contracts</c>.
    /// </summary>
    /// <exception cref="BazaarRequestException">The server answered with an error.</exception>
    /// <exception cref="BazaarConnectionException">The connection ended before an answer came.</exception>
    /// <exception cref="TimeoutException">No answer within <see cref="BazaarClientOptions.RequestTimeout"/>.</exception>
    public async Task<TResponse> RequestAsync<TRequest, TResponse>(string type, TRequest payload, string? stream = null, CancellationToken cancellationToken = default)
    {
        var answer = await RequestCoreAsync(type, stream, _codec.EncodePayload(payload), cancellationToken).ConfigureAwait(false);
        return _codec.DecodePayload<TResponse>(answer);
    }

    /// <summary>Sends a request whose answer carries nothing and waits for the acknowledgement.</summary>
    /// <exception cref="BazaarRequestException">The server answered with an error.</exception>
    public async Task SendAsync<TRequest>(string type, TRequest payload, string? stream = null, CancellationToken cancellationToken = default) =>
        await RequestCoreAsync(type, stream, _codec.EncodePayload(payload), cancellationToken).ConfigureAwait(false);

    /// <summary>Closes the connection and ends <see cref="Events"/>. Outstanding requests fail with <see cref="BazaarConnectionException"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Close the connection first so the transport can send a graceful close; cancelling a pending receive first would abort the socket.
        await _connection.DisposeAsync().ConfigureAwait(false);
        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await _readLoop.ConfigureAwait(false);
            await _heartbeat.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the loops stop when the client is disposed.
        }

        _stop.Dispose();
    }

    private async Task<Envelope> RequestCoreAsync(string type, string? stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);

        string id = $"{_idPrefix}-{Interlocked.Increment(ref _nextId)}";
        var completion = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_readLoop.IsCompleted) throw new BazaarConnectionException("The connection has ended.", CloseCode);
            _pending[id] = completion;
        }

        using var timer = _options.RequestTimeout == Timeout.InfiniteTimeSpan ? null : new CancellationTokenSource(_options.RequestTimeout, _options.TimeProvider);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer?.Token ?? CancellationToken.None);
        try
        {
            var frame = Frame(_codec, new Envelope(_options.ProtocolMajor, type, EnvelopeKind.Request, id, null, stream, null, null, payload));
            await _connection.SendAsync(frame, timeout.Token).ConfigureAwait(false);
            var answer = await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            if (answer.K == EnvelopeKind.Error) throw new BazaarRequestException(_codec.DecodePayload<WireError>(answer));
            return answer;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No answer to '{type}' within {_options.RequestTimeout}.");
        }
        finally
        {
            lock (_gate) _pending.Remove(id);
        }
    }

    private async Task ReadLoopAsync()
    {
        int? closeCode = null;
        try
        {
            while (true)
            {
                var received = await _connection.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                if (received.IsClosed)
                {
                    closeCode = NullIfZero(received.CloseCode);
                    break;
                }

                _lastFrame = _options.TimeProvider.GetUtcNow();
                Envelope envelope;
                try
                {
                    envelope = _codec.Decode(received.Frame.Span);
                }
                catch (WireFormatException)
                {
                    closeCode = WireCloseCodes.BadFrame; // a frame we cannot read ends the session, as doc 02 says for the server
                    break;
                }

                Dispatch(envelope);
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed or heartbeat timeout.
        }
        finally
        {
            CloseCode = closeCode;
            FailPending(closeCode);
            _events.Writer.TryComplete();
            await _stop.CancelAsync().ConfigureAwait(false);
        }
    }

    private void Dispatch(Envelope envelope)
    {
        switch (envelope.K)
        {
            case EnvelopeKind.Response or EnvelopeKind.Error when envelope.Re is not null:
                TaskCompletionSource<Envelope>? pending;
                lock (_gate) _pending.TryGetValue(envelope.Re, out pending);
                pending?.TrySetResult(envelope);
                break;
            case EnvelopeKind.Event when envelope.T != WireTypes.Pong:
                _events.Writer.TryWrite(new BazaarEvent(envelope, _codec));
                break;
            default:
                break; // pong, or an answer to a request we no longer wait for
        }
    }

    private void FailPending(int? closeCode)
    {
        TaskCompletionSource<Envelope>[] waiting;
        lock (_gate) waiting = [.. _pending.Values];
        foreach (var w in waiting) w.TrySetException(new BazaarConnectionException("The connection ended before the server answered.", closeCode));
    }

    /// <summary>Pings at the server's interval and ends the connection after the server's silence limit.</summary>
    private async Task HeartbeatAsync()
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, Welcome.HeartbeatIntervalS));
        var silence = TimeSpan.FromSeconds(Math.Max(1, Welcome.HeartbeatTimeoutS));
        var time = _options.TimeProvider;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(interval, time, _stop.Token).ConfigureAwait(false);
                if (time.GetUtcNow() - _lastFrame >= silence)
                {
                    await _stop.CancelAsync().ConfigureAwait(false);
                    return;
                }

                var ping = new Envelope(_options.ProtocolMajor, WireTypes.Ping, EnvelopeKind.Request, null, null, null, null, null, _codec.EncodePayload(new Ping(null)));
                await _connection.SendAsync(Frame(_codec, ping), _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private static ReadOnlyMemory<byte> Frame(IWireCodec codec, in Envelope envelope)
    {
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(envelope, writer);
        return writer.WrittenMemory;
    }

    private static int? NullIfZero(int? code) => code is 0 ? null : code;
}

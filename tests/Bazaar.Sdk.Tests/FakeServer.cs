using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Sdk.Transport;

namespace Bazaar.Sdk.Tests;

/// <summary>
/// A scripted in-memory server. Encoded frames travel over two channels; the server side decodes them with
/// <see cref="JsonWireCodec"/>. A test scripts how each request type is answered, pushes events by hand and
/// closes the connection with a close code. A request nobody scripted gets an <c>unsupported</c> error, so a missing
/// script fails fast instead of hanging.
/// </summary>
internal sealed class FakeServer : IAsyncDisposable
{
    /// <summary>The principal the welcome names.</summary>
    public static readonly Guid PrincipalId = Guid.Parse("7c1e5a2e-3f4b-4d8a-9b6c-0a1b2c3d4e5f");

    private readonly JsonWireCodec _codec = new();
    private readonly Channel<byte[]> _toClient = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<byte[]> _toServer = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<Envelope> _requests = Channel.CreateUnbounded<Envelope>();
    private readonly ConcurrentDictionary<string, Func<Envelope, Scripted>> _handlers = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private volatile int _closeCode;

    public FakeServer()
    {
        _loop = Task.Run(RunAsync);
    }

    /// <summary>When true the welcome says no protocol version overlaps.</summary>
    public bool UpgradeRequired { get; set; }

    /// <summary>With <see cref="UpgradeRequired"/>: the minimum build the welcome names.</summary>
    public string? MinimumBuild { get; set; }

    /// <summary>When set, the server closes with this code instead of answering hello.</summary>
    public int? HandshakeCloseCode { get; set; }

    /// <summary>The hello the client sent, once the handshake has been read.</summary>
    public Hello? ReceivedHello { get; private set; }

    /// <summary>A transport whose every connection is served by this fake.</summary>
    public ISdkTransport Transport => new FakeTransport(this);

    /// <summary>The welcome a server with <paramref name="principal"/> sends, using the heartbeat values the tests expect (30 s, 90 s).</summary>
    public static Welcome BuildWelcome(Guid principal, bool upgradeRequired = false, string? minimumBuild = null) => new(
        Version: WireProtocol.Major,
        Minor: WireProtocol.Minor,
        Codec: "json",
        PrincipalId: principal,
        ServerTime: TestSupport.Timestamp,
        HeartbeatIntervalS: 30,
        HeartbeatTimeoutS: 90,
        Limits: new WireLimits(256 * 1024, 16, 500),
        Capabilities: [],
        UiRevision: 1,
        UpgradeRequired: upgradeRequired,
        MinimumBuild: minimumBuild);

    /// <summary>Answers requests of <paramref name="type"/> with the payload <paramref name="handler"/> returns.</summary>
    public void Respond<TRequest, TResponse>(string type, Func<TRequest, TResponse> handler) =>
        _handlers[type] = request => new Scripted(ScriptKind.Response, _codec.EncodePayload(handler(_codec.DecodePayload<TRequest>(request))));

    /// <summary>Acknowledges requests of <paramref name="type"/> with a response that carries no payload.</summary>
    public void RespondEmpty(string type) => _handlers[type] = _ => new Scripted(ScriptKind.Response, default);

    /// <summary>Answers requests of <paramref name="type"/> with an <c>err</c> frame.</summary>
    public void Fail(string type, WireError error) => _handlers[type] = _ => new Scripted(ScriptKind.Error, _codec.EncodePayload(error));

    /// <summary>Reads requests of <paramref name="type"/> and never answers them.</summary>
    public void NoAnswer(string type) => _handlers[type] = _ => new Scripted(ScriptKind.None, default);

    /// <summary>Pushes a server event.</summary>
    public void PushEvent<T>(string type, T payload, string? stream = null, long? n = null) =>
        Send(new Envelope(WireProtocol.Major, type, EnvelopeKind.Event, null, null, stream, n, null, _codec.EncodePayload(payload)));

    /// <summary>Pushes an event whose payload is raw JSON the client has no type for.</summary>
    public void PushRawEvent(string type, string json, string? stream = null) =>
        Send(new Envelope(WireProtocol.Major, type, EnvelopeKind.Event, null, null, stream, null, null, Encoding.UTF8.GetBytes(json)));

    /// <summary>Pushes a frame that is not a valid envelope.</summary>
    public void SendRawFrame(string text) => _toClient.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

    /// <summary>Closes the connection with <paramref name="code"/>; 0 sends no close code.</summary>
    public void CloseConnection(int code)
    {
        _closeCode = code;
        _toClient.Writer.TryComplete();
    }

    /// <summary>Waits for the next request the client sent, including ones nobody answers.</summary>
    public async Task<Envelope> NextRequestAsync()
    {
        using var timeout = new CancellationTokenSource(TestSupport.Bound);
        return await _requests.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Returns the next request, or null when none arrives within <paramref name="wait"/>.</summary>
    public async Task<Envelope?> TryNextRequestAsync(TimeSpan wait)
    {
        using var timeout = new CancellationTokenSource(wait);
        try
        {
            return await _requests.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Decodes a request payload the way the server would.</summary>
    public T Decode<T>(Envelope envelope) => _codec.DecodePayload<T>(envelope);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _toServer.Writer.TryComplete();
        _toClient.Writer.TryComplete();
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the loop stops with the fake.
        }

        _stop.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            await foreach (byte[] frame in _toServer.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                Envelope envelope = _codec.Decode(frame);
                if (envelope.T == WireTypes.Hello)
                {
                    OnHello(envelope);
                    continue;
                }

                _requests.Writer.TryWrite(envelope);
                if (envelope.T != WireTypes.Ping) Reply(envelope);
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    private void OnHello(Envelope envelope)
    {
        ReceivedHello = _codec.DecodePayload<Hello>(envelope);
        if (HandshakeCloseCode is { } code)
        {
            CloseConnection(code);
            return;
        }

        Send(new Envelope(WireProtocol.Major, WireTypes.Welcome, EnvelopeKind.Response, null, envelope.Id, null, null, null,
            _codec.EncodePayload(BuildWelcome(PrincipalId, UpgradeRequired, MinimumBuild))));
    }

    private void Reply(Envelope request)
    {
        Scripted scripted = _handlers.TryGetValue(request.T, out var handler)
            ? handler(request)
            : new Scripted(ScriptKind.Error, _codec.EncodePayload(new WireError(WireErrorCodes.Unsupported, $"No scripted answer for {request.T}.", null)));

        switch (scripted.Kind)
        {
            case ScriptKind.Response:
                Send(new Envelope(WireProtocol.Major, request.T, EnvelopeKind.Response, null, request.Id, request.S, null, null, scripted.Payload));
                break;
            case ScriptKind.Error:
                Send(new Envelope(WireProtocol.Major, request.T, EnvelopeKind.Error, null, request.Id, request.S, null, null, scripted.Payload));
                break;
            default:
                break;
        }
    }

    private void Send(Envelope envelope)
    {
        var writer = new System.Buffers.ArrayBufferWriter<byte>();
        _codec.Encode(envelope, writer);
        _toClient.Writer.TryWrite(writer.WrittenMemory.ToArray());
    }

    private enum ScriptKind
    {
        Response,
        Error,
        None,
    }

    private readonly record struct Scripted(ScriptKind Kind, ReadOnlyMemory<byte> Payload);

    private sealed class FakeTransport(FakeServer server) : ISdkTransport
    {
        public ValueTask<ISdkConnection> ConnectAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<ISdkConnection>(new FakeConnection(server));
    }

    private sealed class FakeConnection(FakeServer server) : ISdkConnection
    {
        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            server._toServer.Writer.TryWrite(frame.ToArray());
            return ValueTask.CompletedTask;
        }

        public async ValueTask<SdkReceive> ReceiveAsync(CancellationToken cancellationToken)
        {
            ChannelReader<byte[]> reader = server._toClient.Reader;
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.TryRead(out byte[]? frame)) return SdkReceive.Data(frame);
            }

            return SdkReceive.Closed(server._closeCode);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

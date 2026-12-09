using System.Buffers;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Xunit;

namespace Bazaar.Client.SharedWire.Tests;

/// <summary>WireClient session behaviour against a scripted socket: a close that ends the session, a silent server, and stream drops.</summary>
public sealed class WireClientSessionTests
{
    private static readonly IWireCodec _codec = new JsonWireCodec();

    private sealed class ScriptedConnection(Queue<WireReceive> script, List<byte[]> sent) : IWireConnection
    {
        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            sent.Add(frame.ToArray());
            return ValueTask.CompletedTask;
        }

        public async ValueTask<WireReceive> ReceiveAsync(CancellationToken cancellationToken)
        {
            if (script.Count > 0) return script.Dequeue();
            // Nothing more is scripted: wait until the caller gives up, as a silent server would.
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return default;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ScriptedFactory(params WireReceive[] steps) : IWireTransportFactory
    {
        public List<byte[]> Sent { get; } = [];
        public int Connections { get; private set; }
        private readonly Queue<WireReceive> _script = new(steps);

        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken)
        {
            Connections++;
            return ValueTask.FromResult<IWireConnection>(new ScriptedConnection(_script, Sent));
        }
    }

    private sealed class MemoryCursors : ICursorStore
    {
        private readonly Dictionary<string, StreamCursor> _map = [];
        public StreamCursor Load(string stream) => _map.TryGetValue(stream, out var c) ? c : new StreamCursor(stream, 0, 0);
        public void Save(StreamCursor cursor) => _map[cursor.S] = cursor;
    }

    private static WireReceive WelcomeFrame()
    {
        var welcome = new Welcome(1, 0, _codec.Name, Guid.Empty, DateTimeOffset.UnixEpoch, 30, 90,
            new WireLimits(1 << 20, 32, 200), [], 0, null, null);
        var env = new Envelope(1, WireTypes.Welcome, EnvelopeKind.Response, "h", null, null, null, null, _codec.EncodePayload(welcome));
        var buffer = new ArrayBufferWriter<byte>();
        _codec.Encode(env, buffer);
        return WireReceive.Data(buffer.WrittenMemory.ToArray());
    }

    private static WireClient Client(ScriptedFactory factory, TimeSpan? handshake = null) =>
        new(factory, _codec, new MemoryCursors(), new WireClientOptions
        {
            DeviceId = "device-1",
            DeviceClass = "test",
            ClientBuild = "0.0.0+test",
            BackoffMax = TimeSpan.FromMilliseconds(20),
            HandshakeTimeout = handshake ?? TimeSpan.FromSeconds(15),
        }, TimeProvider.System);

    [Fact]
    public async Task A_request_waiting_when_the_session_ends_for_good_is_released_not_left_hanging()
    {
        // Welcome, then a close with the auth-failed code, which ends the session for good.
        var factory = new ScriptedFactory(WelcomeFrame(), WireReceive.Closed(WireCloseCodes.AuthFailed));
        var client = Client(factory);
        // The request is registered before the session starts, so it is waiting when the close arrives.
        var request = client.RequestAsync<Unsubscribe, Unsubscribe>(WireTypes.Unsubscribe, new Unsubscribe(["gc:x"]), CancellationToken.None);
        var run = client.RunAsync(CancellationToken.None);

        // A hang would surface here as a TimeoutException; the session ending must release the caller with a cancellation.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await run;
        Assert.Equal(WireClientStopReason.AuthFailed, client.Stopped);
    }

    [Fact]
    public async Task A_server_that_never_answers_hello_is_dropped_after_the_handshake_timeout()
    {
        // The socket never delivers welcome. The client must give up on it and try again, not wait forever.
        var factory = new ScriptedFactory();
        var client = Client(factory, handshake: TimeSpan.FromMilliseconds(100));
        using var stop = new CancellationTokenSource();
        var run = client.RunAsync(stop.Token);

        await WaitUntilAsync(() => factory.Connections >= 2, TimeSpan.FromSeconds(5));
        stop.Cancel();
        await run;

        Assert.True(factory.Connections >= 2);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan limit)
    {
        var until = DateTime.UtcNow + limit;
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(10);
    }

    [Fact]
    public async Task A_request_made_after_the_session_ended_is_cancelled_at_once()
    {
        var factory = new ScriptedFactory(WelcomeFrame(), WireReceive.Closed(WireCloseCodes.AuthFailed));
        var client = Client(factory);
        await client.RunAsync(CancellationToken.None);

        var request = client.RequestAsync<Unsubscribe, Unsubscribe>(WireTypes.Unsubscribe, new Unsubscribe(["gc:x"]), CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_message_for_a_stream_this_client_does_not_hold_is_dropped()
    {
        var gc = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
        var message = new WireGcMessage(gc, 1, 1, Guid.NewGuid(), Guid.NewGuid(), "hi", DateTimeOffset.UnixEpoch, false, [], null);
        var env = new Envelope(1, WireTypes.GcMessage, EnvelopeKind.Event, null, null, WireStreams.Gc(gc), null, null, _codec.EncodePayload(message));
        var buffer = new ArrayBufferWriter<byte>();
        _codec.Encode(env, buffer);

        // The server delivers a message on a stream that was never subscribed (or was revoked): it must not reach the caller.
        var factory = new ScriptedFactory(WelcomeFrame(), WireReceive.Data(buffer.WrittenMemory.ToArray()));
        var client = Client(factory);
        using var stop = new CancellationTokenSource();
        var run = client.RunAsync(stop.Token);

        await WaitUntilAsync(() => factory.Connections >= 1, TimeSpan.FromSeconds(5));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        stop.Cancel();
        await run;

        Assert.False(client.Messages.TryRead(out _));
    }

    [Fact]
    public async Task A_request_cancelled_while_the_socket_was_down_is_not_sent_on_reconnect()
    {
        var factory = new ScriptedFactory(WelcomeFrame(), WireReceive.Closed(0), WelcomeFrame(), WireReceive.Closed(WireCloseCodes.AuthFailed));
        var client = Client(factory);
        using var cancel = new CancellationTokenSource();
        var request = client.RequestAsync<Unsubscribe, Unsubscribe>(WireTypes.Unsubscribe, new Unsubscribe(["gc:x"]), cancel.Token);
        cancel.Cancel();

        await client.RunAsync(CancellationToken.None);

        Assert.Equal(2, factory.Connections);
        Assert.DoesNotContain(factory.Sent, frame => System.Text.Encoding.UTF8.GetString(frame).Contains(WireTypes.Unsubscribe, StringComparison.Ordinal));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }
}

using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Calcinato.Sources;
using Bazaar.Contracts.Terminal;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;

namespace Bazaar.Client.Terminal.Wire.Tests;

/// <summary>
/// A head attaches to a server terminal through <see cref="ServerTerminalConnection"/> (doc 55, section 6.1). The server end is a
/// scripted socket that answers <c>pane.frame</c> requests the way section 6.1 describes; the server's own wire adapter is not built yet,
/// so these tests prove the client half over a real <see cref="WireClient"/>, not a live server.
/// </summary>
public sealed class ServerTerminalConnectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (ServerTerminalConnection Connection, ScriptedServer Server) Build()
    {
        var server = new ScriptedServer();
        var client = new WireClient(
            server,
            server.Codec,
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 0 },
            TimeProvider.System);
        return (new ServerTerminalConnection(client, server.Codec), server);
    }

    [Fact]
    public async Task Nothing_connects_until_a_terminal_is_attached()
    {
        var (connection, server) = Build();
        await using var _ = connection;

        await Task.Delay(50, Ct);

        Assert.False(connection.Started);
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public async Task A_head_attaches_to_a_server_terminal_and_receives_its_output()
    {
        var (connection, server) = Build();
        await using var _ = connection;
        await using var source = new RemoteTerminalSource(connection.Hub.ForTerminal("t1"), "t1");

        using var open = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        open.CancelAfter(TimeSpan.FromSeconds(30));
        await source.OpenAsync(80, 24, open.Token);

        Assert.True(connection.Started);
        Assert.True(source.CanWrite);
        Assert.Equal(["pane:t1"], server.Subscribed);
        var open1 = Assert.IsType<TerminalOpen>(Assert.Single(server.Received));
        Assert.Equal((80, 24), (open1.Cols, open1.Rows));

        server.Output("t1", 1, "hello");
        using var read = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        read.CancelAfter(TimeSpan.FromSeconds(30));
        var chunk = await source.Output.ReadAsync(read.Token);

        Assert.Equal(1, chunk.Seq);
        Assert.Equal("hello", Encoding.UTF8.GetString(chunk.Bytes.Span));
    }

    [Fact]
    public async Task Attaching_after_dispose_is_refused()
    {
        var (connection, _) = Build();
        await connection.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => connection.Hub.ForTerminal("t1"));
    }

    /// <summary>A socket that plays the server end of the pane protocol: it opens a terminal on <c>TerminalOpen</c> and answers every request <c>ok</c>.</summary>
    private sealed class ScriptedServer : IWireTransportFactory, IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly List<TerminalFrame> _received = [];
        private readonly List<string> _subscribed = [];
        private Conn? _latest;

        public JsonWireCodec Codec { get; } = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public int Connections { get; private set; }

        public IReadOnlyList<TerminalFrame> Received
        {
            get { lock (_gate) return [.. _received]; }
        }

        public IReadOnlyList<string> Subscribed
        {
            get { lock (_gate) return [.. _subscribed]; }
        }

        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                Connections++;
                _latest = new Conn(this);
                return ValueTask.FromResult<IWireConnection>(_latest);
            }
        }

        public void Output(string terminalId, long seq, string text)
        {
            Conn? conn;
            lock (_gate) conn = _latest;
            conn!.PushPaneFrame("pane:" + terminalId, new TerminalOutput(terminalId, seq, Encoding.UTF8.GetBytes(text)));
        }

        private sealed class Conn(ScriptedServer owner) : IWireConnection
        {
            private readonly Channel<WireReceive> _inbound = Channel.CreateUnbounded<WireReceive>();

            public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
            {
                var env = owner.Codec.Decode(frame.Span);
                switch (env.T)
                {
                    case WireTypes.Hello:
                        Push(new Envelope(1, WireTypes.Welcome, EnvelopeKind.Response, null, env.Id, null, null, DateTimeOffset.UnixEpoch,
                            owner.Codec.EncodePayload(new Welcome(1, 0, "json", Guid.Empty, DateTimeOffset.UnixEpoch, 20, 60,
                                new WireLimits(262144, 32, 200), [], 1, null, null))));
                        break;
                    case WireTypes.Subscribe:
                        lock (owner._gate) owner._subscribed.AddRange(owner.Codec.DecodePayload<Subscribe>(env).Streams.Select(s => s.S));
                        break;
                    case WireTypes.PaneFrame:
                        OnPaneFrame(env);
                        break;
                }

                return ValueTask.CompletedTask;
            }

            public async ValueTask<WireReceive> ReceiveAsync(CancellationToken cancellationToken) =>
                await _inbound.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;

            public void PushPaneFrame(string stream, TerminalFrame frame)
            {
                var payload = new ArrayBufferWriter<byte>();
                using (var json = new Utf8JsonWriter(payload))
                {
                    json.WriteStartObject();
                    json.WriteString("frame"u8, Encoding.UTF8.GetString(TerminalFrameCodec.Encode(frame).Bytes!));
                    json.WriteEndObject();
                }

                Push(new Envelope(1, WireTypes.PaneFrame, EnvelopeKind.Event, null, null, stream, null, DateTimeOffset.UnixEpoch, payload.WrittenSpan.ToArray()));
            }

            private void OnPaneFrame(Envelope request)
            {
                using var doc = JsonDocument.Parse(request.P);
                var decoded = TerminalFrameCodec.Decode(Encoding.UTF8.GetBytes(doc.RootElement.GetProperty("frame").GetString()!));
                var frame = decoded.Frame!;
                lock (owner._gate) owner._received.Add(frame);
                Push(new Envelope(1, WireTypes.PaneFrame, EnvelopeKind.Response, null, request.Id, null, null, DateTimeOffset.UnixEpoch, default));
                if (frame is TerminalOpen open)
                {
                    PushPaneFrame("pane:" + open.TerminalId, new TerminalOpened(open.TerminalId, WriterHeld: false, ReplayFrom: 1));
                }
            }

            private void Push(Envelope env)
            {
                var writer = new ArrayBufferWriter<byte>();
                owner.Codec.Encode(env, writer);
                _inbound.Writer.TryWrite(WireReceive.Data(writer.WrittenSpan.ToArray()));
            }
        }
    }
}

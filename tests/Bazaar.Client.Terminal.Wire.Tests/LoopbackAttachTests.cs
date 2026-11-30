using System.Buffers;
using System.Text;
using System.Threading.Channels;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Calcinato.Abstractions;
using Bazaar.Client.Calcinato.Sources;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Terminal;
using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.Terminal.Wire;
using ClientConnection = Bazaar.Client.Abstractions.Wire.IWireConnection;
using ServerConnection = Bazaar.Server.Wire.Connection.IWireConnection;

namespace Bazaar.Client.Terminal.Wire.Tests;

/// <summary>
/// A head attaches to an agent's terminal through the real client connection and the real server handler (docs/design/55, section 6.1).
/// Only the socket is replaced: the client's frames go straight into <see cref="PaneFrameHandler"/> and its events come straight back,
/// over the real <see cref="WireClient"/>, broker and terminal layer. The server host and its stream gate are not part of this test.
/// </summary>
public sealed class LoopbackAttachTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_owner_attaches_to_an_agents_terminal_replays_its_output_and_sees_new_output()
    {
        var channel = new FakeChannel();
        await using var broker = new TerminalBroker(channel, new DefaultTerminalAccessPolicy(new NoTerminalGrants()), new NoAudit());
        var agent = new TerminalCaller("agent-1", IsOwner: false, IsAgent: true);
        var (opened, info) = await broker.OpenAsync(agent, "agent-1", "vm-1", 80, 24, Ct);
        Assert.True(opened.Ok);
        channel.Pty.Emit("before");
        var id = info!.TerminalId;

        var handler = new PaneFrameHandler(broker, new NoTargets());
        var loopback = new Loopback(handler);
        var client = new WireClient(
            loopback,
            loopback.Codec,
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 0 },
            TimeProvider.System);
        await using var connection = new ServerTerminalConnection(client, loopback.Codec);
        await using var source = new RemoteTerminalSource(connection.Hub.ForTerminal(id), id);

        using var open = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        open.CancelAfter(TimeSpan.FromSeconds(30));
        await source.OpenAsync(80, 24, open.Token);

        Assert.Equal("before", Encoding.UTF8.GetString((await ReadAsync(source)).Bytes.Span));
        channel.Pty.Emit("after");
        var live = await ReadAsync(source);
        Assert.Equal("after", Encoding.UTF8.GetString(live.Bytes.Span));
        Assert.Equal(2, live.Seq);
    }

    [Fact]
    public async Task A_terminal_that_does_not_exist_is_refused_and_opens_nothing()
    {
        var channel = new FakeChannel();
        await using var broker = new TerminalBroker(channel, new DefaultTerminalAccessPolicy(new NoTerminalGrants()), new NoAudit());
        var loopback = new Loopback(new PaneFrameHandler(broker, new NoTargets()));
        var client = new WireClient(
            loopback,
            loopback.Codec,
            new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 0 },
            TimeProvider.System);
        await using var connection = new ServerTerminalConnection(client, loopback.Codec);
        await using var source = new RemoteTerminalSource(connection.Hub.ForTerminal("nope"), "nope");

        using var open = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        open.CancelAfter(TimeSpan.FromSeconds(30));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => source.OpenAsync(80, 24, open.Token));

        Assert.Contains("terminal.not_found", error.Message);

        Assert.Empty(channel.OpenedVms);
    }

    private static async Task<TerminalChunk> ReadAsync(RemoteTerminalSource source)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        return await source.Output.ReadAsync(cts.Token);
    }

    private sealed class NoTargets : ITerminalTargetResolver
    {
        public ValueTask<TerminalTarget?> ResolveAsync(TerminalCaller caller, string? agentId, CancellationToken ct) =>
            ValueTask.FromResult<TerminalTarget?>(null);
    }

    private sealed class NoAudit : ITerminalAudit
    {
        public ValueTask RecordAsync(string kind, TerminalCaller caller, string terminalId, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private sealed class FakeChannel : IGuestPtyChannel
    {
        public bool IsAvailable => true;

        public List<string> OpenedVms { get; } = [];

        public FakePty Pty { get; } = new();

        public Task<IGuestPty> OpenAsync(string vmId, string terminalId, int cols, int rows, CancellationToken ct)
        {
            OpenedVms.Add(vmId);
            return Task.FromResult<IGuestPty>(Pty);
        }
    }

    private sealed class FakePty : IGuestPty
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ChannelReader<byte[]> Output => _output.Reader;

        public Task<int> Exited => _exit.Task;

        public void Emit(string text) => _output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask ResizeAsync(int cols, int rows, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync()
        {
            _output.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The socket: client frames go to the handler as the owner's connection, and the connection's events come back as frames.</summary>
    private sealed class Loopback(PaneFrameHandler handler) : IWireTransportFactory
    {
        public JsonWireCodec Codec { get; } = new();

        public ValueTask<ClientConnection> ConnectAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<ClientConnection>(new Conn(this));

        private sealed class Conn(Loopback owner) : ClientConnection, ServerConnection
        {
            private readonly Channel<WireReceive> _inbound = Channel.CreateUnbounded<WireReceive>();
            private readonly CancellationTokenSource _closed = new();

            public Guid ConnectionId { get; } = Guid.CreateVersion7();

            public Bazaar.Server.Wire.Connection.PrincipalRef Principal { get; } = new(Guid.CreateVersion7(), "owner");

            public string DeviceId => "test";

            public string DeviceClass => "linux";

            public IWireCodec Codec => owner.Codec;

            public IReadOnlyList<StreamCursor> HelloCursors => [];

            public Bazaar.Server.Wire.Sync.ISubscriptionSession? Subscriptions => null;

            public CancellationToken Closed => _closed.Token;

            public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
            {
                var env = owner.Codec.Decode(frame.Span);
                if (env.T == WireTypes.Hello)
                {
                    Push(new Envelope(1, WireTypes.Welcome, EnvelopeKind.Response, null, env.Id, null, null, DateTimeOffset.UnixEpoch,
                        owner.Codec.EncodePayload(new Welcome(1, 0, "json", Guid.Empty, DateTimeOffset.UnixEpoch, 20, 60,
                            new WireLimits(262144, 32, 200), [], 1, null, null))));
                }
                else if (env.T == WireTypes.PaneFrame && env.K == EnvelopeKind.Request)
                {
                    var reply = await owner.HandleAsync(this, env, cancellationToken).ConfigureAwait(false);
                    Push(reply.IsOk
                        ? new Envelope(1, WireTypes.PaneFrame, EnvelopeKind.Response, null, env.Id, null, null, DateTimeOffset.UnixEpoch, default)
                        : new Envelope(1, WireTypes.PaneFrame, EnvelopeKind.Error, null, env.Id, null, null, DateTimeOffset.UnixEpoch, owner.Codec.EncodePayload(reply.Error!)));
                }
            }

            public async ValueTask<WireReceive> ReceiveAsync(CancellationToken cancellationToken) =>
                await _inbound.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);

            public ValueTask DisposeAsync()
            {
                _closed.Cancel();
                _closed.Dispose();
                return ValueTask.CompletedTask;
            }

            public bool TryEnqueueEvent(Envelope envelope)
            {
                Push(envelope);
                return true;
            }

            public bool TryEnqueueLagged(Lagged lagged) => true;

            ValueTask ServerConnection.CloseAsync(int closeCode, string reason) => ValueTask.CompletedTask;

            private void Push(Envelope env)
            {
                var writer = new ArrayBufferWriter<byte>();
                owner.Codec.Encode(env, writer);
                _inbound.Writer.TryWrite(WireReceive.Data(writer.WrittenSpan.ToArray()));
            }
        }

        private ValueTask<Bazaar.Server.Wire.Connection.WireReply> HandleAsync(ServerConnection connection, Envelope request, CancellationToken ct) =>
            handler.HandleAsync(new Bazaar.Server.Wire.Connection.WireRequestContext(connection, request), ct);
    }
}

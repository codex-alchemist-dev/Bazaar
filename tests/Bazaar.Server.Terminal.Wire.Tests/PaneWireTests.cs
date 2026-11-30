using System.Text;
using System.Threading.Channels;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Terminal;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.Server.Terminal.Abstractions;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Terminal.Wire.Tests;

/// <summary>The terminal module over the wire seams (docs/design/55, section 6.1): the <c>pane.frame</c> handler and the owner-only stream gate.</summary>
public sealed class PaneWireTests
{
    private static readonly JsonWireCodec _codec = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(PrincipalKind.Owner, "pane:t1", true)]
    [InlineData(PrincipalKind.Human, "pane:t1", false)]
    [InlineData(PrincipalKind.Agent, "pane:t1", false)]
    [InlineData(PrincipalKind.Owner, "pane:", false)]
    [InlineData(PrincipalKind.Owner, "pane:bad id", false)]
    public async Task The_gate_admits_the_owner_to_a_valid_pane_stream_only(PrincipalKind kind, string stream, bool allowed)
    {
        var gate = new PaneStreamGate();

        Assert.Equal("pane:", gate.Prefix);
        Assert.Equal(allowed, await gate.CanSubscribeAsync(Guid.NewGuid(), kind, stream, Ct));
    }

    [Fact]
    public async Task The_owner_opens_a_terminal_and_receives_the_opened_frame_and_output_as_pane_events()
    {
        using var rig = new Rig();
        var connection = new FakeConnection("owner");

        var reply = await rig.Handler.HandleAsync(Request(connection, "pane:t1", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);
        Assert.True(reply.IsOk);

        var opened = Assert.IsType<TerminalOpened>(await connection.NextFrameAsync());
        Assert.Equal(1, rig.Handler.ActiveConnections);

        rig.Channel.Pty.Emit("hello");
        var output = Assert.IsType<TerminalOutput>(await connection.NextFrameAsync());
        Assert.Equal(opened.TerminalId, output.TerminalId);
        Assert.Equal("pane:" + opened.TerminalId, connection.Streams[^1]);
        Assert.Equal("hello", Encoding.UTF8.GetString(output.Bytes));
    }

    [Fact]
    public async Task A_new_terminal_id_comes_back_in_one_opened_frame_on_the_request_stream_to_the_requesting_connection_only()
    {
        using var rig = new Rig();
        var requester = new FakeConnection("owner");
        var other = new FakeConnection("owner");

        await rig.Handler.HandleAsync(Request(requester, "pane:t1", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);
        var opened = Assert.IsType<TerminalOpened>(await requester.NextFrameAsync());

        // The server assigned its own id and told the client on the stream the client already holds.
        Assert.NotEqual("t1", opened.TerminalId);
        Assert.Equal("pane:t1", requester.Streams.Single());

        // The attach that follows is an ordinary open of the assigned id: it answers on the assigned stream, with no alias.
        await rig.Handler.HandleAsync(Request(requester, "pane:" + opened.TerminalId, new TerminalOpen(opened.TerminalId, null, 80, 24)), Ct);
        var attached = Assert.IsType<TerminalOpened>(await requester.NextFrameAsync());
        Assert.Equal(opened.TerminalId, attached.TerminalId);
        Assert.Equal(["pane:t1", "pane:" + opened.TerminalId], requester.EveryStream);

        // Output follows the assigned stream, and no other connection saw any of it.
        rig.Channel.Pty.Emit("x");
        Assert.IsType<TerminalOutput>(await requester.NextFrameAsync());
        Assert.Equal(["pane:t1", "pane:" + opened.TerminalId, "pane:" + opened.TerminalId], requester.EveryStream);
        Assert.Empty(other.EveryStream);
    }

    [Fact]
    public async Task A_target_that_cannot_be_resolved_is_a_terminal_error_frame_not_a_terminal()
    {
        using var rig = new Rig { Resolve = false };
        var connection = new FakeConnection("owner");

        var reply = await rig.Handler.HandleAsync(Request(connection, "pane:t1", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);

        Assert.True(reply.IsOk);
        Assert.IsType<TerminalError>(await connection.NextFrameAsync());
        Assert.Empty(rig.Channel.Opened);
    }

    [Theory]
    [InlineData("human")]
    [InlineData("agent")]
    public async Task A_principal_that_is_not_the_owner_is_refused_and_nothing_opens(string kind)
    {
        using var rig = new Rig();
        var connection = new FakeConnection(kind);

        var reply = await rig.Handler.HandleAsync(Request(connection, "pane:t1", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);

        Assert.False(reply.IsOk);
        Assert.Equal(WireErrorCodes.NotFound, reply.Error!.Code);
        Assert.Empty(rig.Channel.Opened);
        Assert.Equal(0, rig.Handler.ActiveConnections);
    }

    [Fact]
    public async Task A_request_on_a_stream_that_is_not_a_pane_stream_is_a_bad_request()
    {
        using var rig = new Rig();
        var connection = new FakeConnection("owner");

        var reply = await rig.Handler.HandleAsync(Request(connection, "presence", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);

        Assert.False(reply.IsOk);
        Assert.Equal(WireErrorCodes.BadRequest, reply.Error!.Code);
    }

    [Fact]
    public async Task Closing_the_connection_drops_its_terminal_state()
    {
        using var rig = new Rig();
        var connection = new FakeConnection("owner");
        await rig.Handler.HandleAsync(Request(connection, "pane:t1", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);
        await connection.NextFrameAsync();

        await connection.CloseAsync();

        await UntilAsync(() => rig.Handler.ActiveConnections == 0);
    }

    [Fact]
    public async Task The_component_registers_the_handler_and_the_gate_and_the_broker_stays_fail_closed_without_a_vm_backend()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        new TerminalModule().AddServices(services, configuration);
        new TerminalWireComponent().AddServices(services, configuration);
        await using var provider = services.BuildServiceProvider();

        var handler = Assert.Single(provider.GetServices<IWireRequestHandler>());
        Assert.Equal(WireTypes.PaneFrame, handler.Type);
        Assert.IsType<PaneStreamGate>(Assert.Single(provider.GetServices<Bazaar.Server.Wire.Sync.IStreamPrefixGate>()));

        var connection = new FakeConnection("owner");
        var reply = await handler.HandleAsync(Request(connection, "pane:t1", new TerminalOpen("t1", "agent-1", 80, 24)), Ct);
        Assert.True(reply.IsOk);
        Assert.IsType<TerminalError>(await connection.NextFrameAsync());
    }

    private static WireRequestContext Request(FakeConnection connection, string stream, TerminalFrame frame) =>
        new(connection, new Envelope(
            1, WireTypes.PaneFrame, EnvelopeKind.Request, "req-1", null, stream, null, null,
            _codec.EncodePayload(new PaneFrame(Encoding.UTF8.GetString(TerminalFrameCodec.Encode(frame).Bytes!)))));

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("condition not reached");
            }

            await Task.Delay(5, Ct);
        }
    }

    private sealed class Rig : IDisposable
    {
        public Rig()
        {
            Channel = new FakeChannel();
            var broker = new TerminalBroker(Channel, new DefaultTerminalAccessPolicy(new NoTerminalGrants()), new NoAudit());
            Handler = new PaneFrameHandler(broker, new Resolver(this));
        }

        public bool Resolve { get; set; } = true;

        public FakeChannel Channel { get; }

        public PaneFrameHandler Handler { get; }

        public void Dispose()
        {
        }

        private sealed class Resolver(Rig rig) : ITerminalTargetResolver
        {
            public ValueTask<TerminalTarget?> ResolveAsync(TerminalCaller caller, string? agentId, CancellationToken ct) =>
                ValueTask.FromResult(rig.Resolve && agentId is not null ? new TerminalTarget(agentId, "vm-1") : null);
        }
    }

    private sealed class NoAudit : ITerminalAudit
    {
        public ValueTask RecordAsync(string kind, TerminalCaller caller, string terminalId, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private sealed class FakeChannel : IGuestPtyChannel
    {
        public bool IsAvailable => true;

        public List<string> Opened { get; } = [];

        public FakePty Pty { get; } = new();

        public Task<IGuestPty> OpenAsync(string vmId, string terminalId, int cols, int rows, CancellationToken ct)
        {
            Opened.Add(vmId);
            return Task.FromResult<IGuestPty>(Pty);
        }
    }

    private sealed class FakePty : IGuestPty
    {
        private readonly Channel<byte[]> _output = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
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

    private sealed class FakeConnection(string kind) : IWireConnection, IDisposable
    {
        private readonly Channel<Envelope> _events = System.Threading.Channels.Channel.CreateUnbounded<Envelope>();
        private readonly CancellationTokenSource _closed = new();
        private readonly List<string> _streams = [];

        public Guid ConnectionId { get; } = Guid.CreateVersion7();

        public PrincipalRef Principal { get; } = new(Guid.CreateVersion7(), kind);

        public string DeviceId => "test";

        public string DeviceClass => "test";

        public IWireCodec Codec => _codec;

        public IReadOnlyList<StreamCursor> HelloCursors => [];

        public Bazaar.Server.Wire.Sync.ISubscriptionSession? Subscriptions => null;

        public CancellationToken Closed => _closed.Token;

        public IReadOnlyList<string> Streams
        {
            get { lock (_streams) return [.. _streams.Distinct()]; }
        }

        public IReadOnlyList<string> EveryStream
        {
            get { lock (_streams) return [.. _streams]; }
        }

        public bool TryEnqueueEvent(Envelope envelope)
        {
            Assert.Equal(WireTypes.PaneFrame, envelope.T);
            lock (_streams) _streams.Add(envelope.S!);
            return _events.Writer.TryWrite(envelope);
        }

        public bool TryEnqueueLagged(Lagged lagged) => true;

        public ValueTask CloseAsync(int closeCode, string reason)
        {
            _closed.Cancel();
            return ValueTask.CompletedTask;
        }

        public void Dispose() => _closed.Dispose();

        public ValueTask CloseAsync()
        {
            _closed.Cancel();
            return ValueTask.CompletedTask;
        }

        public async Task<TerminalFrame> NextFrameAsync()
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var envelope = await _events.Reader.ReadAsync(cts.Token);
            var text = _codec.DecodePayload<PaneFrame>(envelope).Frame;
            var decoded = TerminalFrameCodec.Decode(Encoding.UTF8.GetBytes(text));
            Assert.True(decoded.IsSuccess, decoded.Detail);
            return decoded.Frame!;
        }
    }
}

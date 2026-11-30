using System.Threading.Channels;
using Bazaar.Client.Calcinato.Sources;
using Bazaar.Contracts.Terminal;

namespace Bazaar.Client.Calcinato.Tests.Sources;

/// <summary>Starting a new server terminal: the server assigns the id and the client attaches to it (doc 55, section 6.2 [PROPOSED]).</summary>
public sealed class NewRemoteTerminalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_assigned_id_from_TerminalOpened_is_attached_the_ordinary_way()
    {
        var hub = new RoutingHub();
        var host = new TerminalHost(null, hub);

        var task = host.OpenNewRemoteAsync("agent-1", 100, 30, Ct);
        var request = await hub.NextRequestWireAsync();
        var open = Assert.IsType<TerminalOpen>(Assert.Single(request.Sent));
        Assert.Equal("agent-1", open.AgentId);
        Assert.Equal((100, 30), (open.Cols, open.Rows));

        // The server answers on the stream the client named, with the id it assigned.
        var assigned = hub.Wire("srv-7");
        request.Push(new TerminalOpened("srv-7", WriterHeld: false, ReplayFrom: 1));
        await Eventually.TrueAsync(() => assigned.Sent.Count == 1);
        var attach = Assert.IsType<TerminalOpen>(assigned.Sent[0]);
        Assert.Equal(("srv-7", null), (attach.TerminalId, attach.AgentId));

        assigned.Push(new TerminalOpened("srv-7", WriterHeld: false, ReplayFrom: 1));
        await using var source = await task;
        Assert.True(source.CanWrite);

        assigned.Push(new TerminalOutput("srv-7", 1, [0x41]));
        Assert.Equal(1, (await Eventually.NextAsync(source.Output)).Seq);
    }

    [Fact]
    public async Task A_refusal_on_the_request_stream_fails_the_open_and_nothing_attaches()
    {
        var hub = new RoutingHub();

        var task = RemoteTerminalSource.OpenNewAsync(hub, "agent-1", 80, 24, 16, Ct);
        var request = await hub.NextRequestWireAsync();
        request.Push(new TerminalError(request.Id, "terminal.not_found", "no such agent or VM"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
        Assert.Single(hub.Requested);
    }

    [Fact]
    public async Task A_wire_that_closes_before_an_id_is_assigned_fails_the_open()
    {
        var hub = new RoutingHub();

        var task = RemoteTerminalSource.OpenNewAsync(hub, "agent-1", 80, 24, 16, Ct);
        var request = await hub.NextRequestWireAsync();
        request.Close();

        await Assert.ThrowsAsync<InvalidOperationException>(() => task);
    }

    private sealed class RoutingHub : ITerminalWireHub
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, RoutedWire> _wires = [];
        private readonly List<string> _requested = [];

        public IReadOnlyList<string> Requested
        {
            get { lock (_gate) return [.. _requested]; }
        }

        public ITerminalWire ForTerminal(string id)
        {
            lock (_gate)
            {
                _requested.Add(id);
                return Get(id);
            }
        }

        /// <summary>The wire for an id, created if the client has not asked for it yet. Not recorded as a request.</summary>
        public RoutedWire Wire(string id)
        {
            lock (_gate)
            {
                return Get(id);
            }
        }

        public async Task<RoutedWire> NextRequestWireAsync()
        {
            await Eventually.TrueAsync(() =>
            {
                lock (_gate)
                {
                    return _wires.Values.Any(w => w.Sent.Count > 0);
                }
            });
            lock (_gate)
            {
                return _wires.Values.First(w => w.Sent.Count > 0);
            }
        }

        private RoutedWire Get(string id)
        {
            if (!_wires.TryGetValue(id, out var wire))
            {
                wire = new RoutedWire(id);
                _wires[id] = wire;
            }

            return wire;
        }
    }

    private sealed class RoutedWire(string id) : ITerminalWire
    {
        private readonly FakeWire _inner = new();

        public string Id { get; } = id;

        public ChannelReader<TerminalFrame> Incoming => _inner.Incoming;

        public IReadOnlyList<TerminalFrame> Sent => _inner.Sent;

        public ValueTask SendAsync(TerminalFrame frame, CancellationToken ct) => _inner.SendAsync(frame, ct);

        public void Push(TerminalFrame frame) => _inner.Push(frame);

        public void Close() => _inner.Close();
    }
}

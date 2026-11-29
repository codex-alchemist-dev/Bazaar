using System.Threading.Channels;
using Bazaar.Server.VmTransport.Vsock;

namespace Bazaar.Server.VmTransport.Vsock.Tests;

/// <summary>vsock listener matching, driven by fake peers because real vsock peers cannot exist in the cloud build.</summary>
public class VsockListenerTests
{
    [Fact]
    public async Task Vsock_listener_matches_the_peer_cid_and_rejects_others()
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new VsockListener(acceptor: acceptor);
        var wait = listener.AcceptAsync("42", CancellationToken.None);

        var intruder = new TrackedStream();
        acceptor.Offer("43", intruder);
        acceptor.Offer("42", new TrackedStream());
        await using var connection = await wait.AsTask().WithinAsync();

        Assert.True(intruder.Disposed);
        Assert.Equal("42", connection.PeerVmId);
        Assert.Equal(GuestTransportKind.Vsock, connection.Kind);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-3")]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("4294967296")]
    public async Task Vsock_listener_refuses_a_value_that_is_not_a_guest_cid(string vmId)
    {
        await using var listener = new VsockListener(acceptor: new FakeAcceptor());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => listener.AcceptAsync(vmId, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task A_listener_rebuilds_its_socket_layer_after_an_io_failure()
    {
        var acceptor = new FakeAcceptor { FailNext = true };
        await using var listener = new VsockListener(acceptor: acceptor);
        var wait = listener.AcceptAsync("42", CancellationToken.None);

        acceptor.Offer("42", new TrackedStream());

        await using var connection = await wait.AsTask().WithinAsync();
        Assert.Equal("42", connection.PeerVmId);
    }

    [Fact]
    public void The_default_vsock_port_is_5000()
    {
        Assert.Equal(5000u, VsockListenerOptions.DefaultPort);
        Assert.Equal(5000u, new VsockListenerOptions().Port);
    }

    /// <summary>A socket layer the test drives: it yields the peers the test offers, with whatever id the test says the kernel reported.</summary>
    private sealed class FakeAcceptor : IPeerAcceptor
    {
        private readonly Channel<AcceptedPeer> _peers = Channel.CreateUnbounded<AcceptedPeer>();

        public bool FailNext { get; set; }

        public void Offer(string peerId, Stream stream) => _peers.Writer.TryWrite(new AcceptedPeer(peerId, stream));

        public ValueTask<AcceptedPeer> AcceptAsync(CancellationToken ct)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("the socket layer broke");
            }

            return _peers.Reader.ReadAsync(ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TrackedStream : MemoryStream
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}

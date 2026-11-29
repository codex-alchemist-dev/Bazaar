using System.Threading.Channels;
using Bazaar.Server.VmTransport.HyperVSocket;

namespace Bazaar.Server.VmTransport.HyperVSocket.Tests;

/// <summary>Hyper-V socket listener matching, driven by fake peers because real Hyper-V peers cannot exist in the cloud build.</summary>
public class HvSocketListenerTests
{
    private const string _vmA = "6f1c3b7a-2d48-4f6e-9a35-1b2c3d4e5f60";
    private const string _vmB = "0a0b0c0d-1111-2222-3333-444455556666";

    [Fact]
    public async Task HvSocket_listener_rejects_a_peer_whose_hypervisor_reported_id_is_another_vm()
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new HvSocketListener(acceptor: acceptor);
        var wait = listener.AcceptAsync(_vmA, CancellationToken.None);

        var intruder = new TrackedStream();
        acceptor.Offer(_vmB, intruder);
        var real = new TrackedStream();
        acceptor.Offer(_vmA, real);
        await using var connection = await wait.AsTask().WithinAsync();

        Assert.True(intruder.Disposed);
        Assert.Same(real, connection.Stream);
        Assert.Equal(_vmA, connection.PeerVmId);
        Assert.Equal(GuestTransportKind.HvSocket, connection.Kind);
    }

    [Fact]
    public async Task HvSocket_listener_matches_a_guid_written_in_any_case_or_braces()
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new HvSocketListener(acceptor: acceptor);
        var wait = listener.AcceptAsync("{" + _vmA.ToUpperInvariant() + "}", CancellationToken.None);

        acceptor.Offer(_vmA, new TrackedStream());

        await using var connection = await wait.AsTask().WithinAsync();
        Assert.Equal(_vmA, connection.PeerVmId);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task HvSocket_listener_refuses_a_vm_id_that_is_not_a_vm_guid(string vmId)
    {
        await using var listener = new HvSocketListener(acceptor: new FakeAcceptor());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => listener.AcceptAsync(vmId, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task The_accept_loop_survives_an_exception_that_is_not_an_io_failure()
    {
        var acceptor = new FakeAcceptor { FailWith = new InvalidOperationException("surprise") };
        await using var listener = new HvSocketListener(acceptor: acceptor);
        var wait = listener.AcceptAsync(_vmA, CancellationToken.None);

        acceptor.Offer(_vmA, new TrackedStream());

        await using var connection = await wait.AsTask().WithinAsync();
        Assert.Equal(_vmA, connection.PeerVmId);
    }

    /// <summary>A socket layer the test drives: it yields the peers the test offers, with whatever id the test says the hypervisor reported.</summary>
    private sealed class FakeAcceptor : IPeerAcceptor
    {
        private readonly Channel<AcceptedPeer> _peers = Channel.CreateUnbounded<AcceptedPeer>();

        public Exception? FailWith { get; set; }

        public void Offer(string peerId, Stream stream) => _peers.Writer.TryWrite(new AcceptedPeer(peerId, stream));

        public ValueTask<AcceptedPeer> AcceptAsync(CancellationToken ct)
        {
            if (FailWith is { } failure)
            {
                FailWith = null;
                throw failure;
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

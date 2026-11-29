using System.Threading.Channels;
using Bazaar.Server.VmTransport.HyperVSocket;

namespace Bazaar.Server.VmTransport.HyperVSocket.Tests.Adversarial;

/// <summary>Hyper-V peers that are labelled as another VM, repeated, or carry ids written in odd forms.</summary>
public class HvSocketHostileTests
{
    private const string _vmA = "6f1c3b7a-2d48-4f6e-9a35-1b2c3d4e5f60";
    private const string _vmB = "0a0b0c0d-1111-2222-3333-444455556666";

    [Fact]
    public async Task Hyperv_peers_that_the_hypervisor_labels_as_another_vm_or_garbage_are_closed()
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new HvSocketListener(acceptor: acceptor);
        var wait = listener.AcceptAsync(_vmA, CancellationToken.None);

        var other = new TrackedStream();
        var garbage = new TrackedStream();
        var empty = new TrackedStream();
        acceptor.Offer(_vmB, other);
        acceptor.Offer("not-a-guid", garbage);
        acceptor.Offer("", empty);
        var real = new TrackedStream();
        acceptor.Offer(_vmA, real);
        await using var connection = await wait.AsTask().WithinAsync();

        Assert.True(other.Disposed);
        Assert.True(garbage.Disposed);
        Assert.True(empty.Disposed);
        Assert.Same(real, connection.Stream);
    }

    [Theory]
    [InlineData("6F1C3B7A-2D48-4F6E-9A35-1B2C3D4E5F60")]
    [InlineData("{6f1c3b7a-2d48-4f6e-9a35-1b2c3d4e5f60}")]
    [InlineData("6f1c3b7a2d484f6e9a351b2c3d4e5f60")]
    [InlineData("(6f1c3b7a-2d48-4f6e-9a35-1b2c3d4e5f60)")]
    public async Task Guid_forms_all_normalise_to_one_id(string written)
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new HvSocketListener(acceptor: acceptor);
        var wait = listener.AcceptAsync(written, CancellationToken.None);

        acceptor.Offer(_vmA, new TrackedStream());

        await using var connection = await wait.AsTask().WithinAsync();
        Assert.Equal(_vmA, connection.PeerVmId);
    }

    [Fact]
    public async Task A_second_connection_after_a_hyperv_waiter_was_served_is_closed()
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new HvSocketListener(acceptor: acceptor);
        var wait = listener.AcceptAsync(_vmA, CancellationToken.None);
        acceptor.Offer(_vmA, new TrackedStream());
        await using var served = await wait.AsTask().WithinAsync();

        var again = new TrackedStream();
        acceptor.Offer(_vmA, again);
        await Task.Delay(100);

        Assert.True(again.Disposed);
    }

    private sealed class FakeAcceptor : IPeerAcceptor
    {
        private readonly Channel<AcceptedPeer> _peers = Channel.CreateUnbounded<AcceptedPeer>();

        public void Offer(string peerId, Stream stream) => _peers.Writer.TryWrite(new AcceptedPeer(peerId, stream));

        public ValueTask<AcceptedPeer> AcceptAsync(CancellationToken ct) => _peers.Reader.ReadAsync(ct);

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

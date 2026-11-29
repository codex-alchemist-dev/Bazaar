using System.Threading.Channels;
using Bazaar.Server.VmTransport.Vsock;

namespace Bazaar.Server.VmTransport.Vsock.Tests.Adversarial;

/// <summary>vsock ids written in odd forms, and peers the kernel labels as another CID.</summary>
public class VsockHostileTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("00002")]
    [InlineData("+3")]
    [InlineData(" 3")]
    [InlineData("3 ")]
    [InlineData("-3")]
    [InlineData("0x3")]
    [InlineData("3.0")]
    [InlineData("4294967296")]
    [InlineData("")]
    public async Task Vsock_ids_that_are_not_a_plain_guest_cid_are_refused(string written)
    {
        await using var listener = new VsockListener(acceptor: new FakeAcceptor());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => listener.AcceptAsync(written, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Vsock_ids_with_leading_zeros_normalise_and_other_cids_are_closed()
    {
        var acceptor = new FakeAcceptor();
        await using var listener = new VsockListener(acceptor: acceptor);
        var wait = listener.AcceptAsync("0003", CancellationToken.None);

        var host = new TrackedStream();
        var other = new TrackedStream();
        acceptor.Offer("2", host);
        acceptor.Offer("4", other);
        var real = new TrackedStream();
        acceptor.Offer("3", real);
        await using var connection = await wait.AsTask().WithinAsync();

        Assert.True(host.Disposed);
        Assert.True(other.Disposed);
        Assert.Equal("3", connection.PeerVmId);
        Assert.Same(real, connection.Stream);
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

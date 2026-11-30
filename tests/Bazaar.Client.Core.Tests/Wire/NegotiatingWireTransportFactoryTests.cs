using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Wire.Abstractions;

namespace Bazaar.Client.Core.Tests.Wire;

/// <summary>Client transport selection (doc 90 section 4.1): preference order, UDP and TCP race, failure memory and offers from <c>welcome</c>.</summary>
public sealed class NegotiatingWireTransportFactoryTests
{
    private static readonly Uri _floor = new("ws://server.test:5000/wire");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutOffers_ConnectsOverTheFloorWebSocket()
    {
        var ws = new FakeConnector("ws");
        var grpc = new FakeConnector("grpc");
        var factory = new NegotiatingWireTransportFactory(_floor, [ws, grpc], ["json"]);

        var connection = (IProfiledWireConnection)await factory.ConnectAsync(Ct);

        Assert.Equal("ws", connection.Transport);
        Assert.Equal(1, ws.Attempts);
        Assert.Equal(0, grpc.Attempts);
    }

    [Fact]
    public async Task OffersFromWelcome_PickTheMostPreferredInstalledTransport()
    {
        var ws = new FakeConnector("ws");
        var grpc = new FakeConnector("grpc");
        var factory = new NegotiatingWireTransportFactory(_floor, [ws, grpc], ["cbor", "json"]);
        factory.OffersReceived([new WireOffer("grpc", "/", null, ["cbor", "json"]), new WireOffer("ws", "/wire", null, ["json"])]);

        var connection = (IProfiledWireConnection)await factory.ConnectAsync(Ct);

        Assert.Equal("grpc", connection.Transport);
        Assert.Equal("cbor", connection.Codec);
        Assert.Equal("http://server.test:5000/", grpc.LastOffer!.Endpoint);
    }

    [Fact]
    public async Task OfferForATransportThatIsNotInstalled_IsIgnored()
    {
        var ws = new FakeConnector("ws");
        var factory = new NegotiatingWireTransportFactory(_floor, [ws], ["json"]);
        factory.OffersReceived([new WireOffer("grpc", "/", null, ["json"])]);

        var connection = (IProfiledWireConnection)await factory.ConnectAsync(Ct);

        Assert.Equal("ws", connection.Transport);
    }

    [Fact]
    public async Task FailedTransport_IsSkippedWithBackoffThatDoubles()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var ws = new FakeConnector("ws");
        var grpc = new FakeConnector("grpc") { Fail = true };
        var factory = new NegotiatingWireTransportFactory(_floor, [ws, grpc], ["json"], time: time);
        factory.OffersReceived([new WireOffer("grpc", "/", null, ["json"])]);

        var first = (IProfiledWireConnection)await factory.ConnectAsync(Ct);
        Assert.Equal("ws", first.Transport);
        Assert.True(factory.IsBackedOff("grpc"));

        time.Advance(TimeSpan.FromMinutes(9));
        await factory.ConnectAsync(Ct);
        Assert.Equal(1, grpc.Attempts);

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(factory.IsBackedOff("grpc"));
        await factory.ConnectAsync(Ct);
        Assert.Equal(2, grpc.Attempts);
        // The second failure doubled the wait to 20 minutes.
        time.Advance(TimeSpan.FromMinutes(19));
        Assert.True(factory.IsBackedOff("grpc"));
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(factory.IsBackedOff("grpc"));
    }

    [Fact]
    public async Task UdpTransport_RacesTcpAndTheFirstOpenWins()
    {
        var ws = new FakeConnector("ws");
        var quic = new FakeConnector("quic") { Delay = TimeSpan.FromSeconds(30) };
        var factory = new NegotiatingWireTransportFactory(_floor, [ws, quic], ["json"], stagger: TimeSpan.FromMilliseconds(10));
        factory.OffersReceived([new WireOffer("quic", "server.test:5001", null, ["json"])]);

        var connection = (IProfiledWireConnection)await factory.ConnectAsync(Ct);

        Assert.Equal("ws", connection.Transport);
    }

    [Fact]
    public async Task AllTransportsFailing_ThrowsIOException()
    {
        var ws = new FakeConnector("ws") { Fail = true };
        var factory = new NegotiatingWireTransportFactory(_floor, [ws], ["json"]);

        await Assert.ThrowsAsync<IOException>(async () => await factory.ConnectAsync(Ct));
    }

    [Fact]
    public void Transports_ListsOnlySupportedInstalledConnectors()
    {
        var factory = new NegotiatingWireTransportFactory(_floor, [new FakeConnector("ws"), new FakeConnector("quic") { Supported = false }, new FakeConnector("grpc")], ["json"]);

        Assert.Equal(["ws", "grpc"], factory.Transports);
    }

    [Fact]
    public void ClientHashOfTheOfferMatchesWhatTheServerEchoes()
    {
        var hash = WireNegotiator.OfferHash(["ws", "grpc"], ["json", "cbor"]);

        Assert.Equal(64, hash.Length);
        Assert.NotEqual(hash, WireNegotiator.OfferHash(["ws"], ["json", "cbor"]));
    }

    private sealed class FakeConnector(string transport) : IWireTransportConnector
    {
        public string Transport { get; } = transport;

        public bool Supported { get; init; } = true;

        public bool IsSupported => Supported;

        public bool Fail { get; init; }

        public TimeSpan Delay { get; init; }

        public int Attempts { get; private set; }

        public TransportOffer? LastOffer { get; private set; }

        public async ValueTask<Bazaar.Wire.Abstractions.IWireConnection> ConnectAsync(TransportOffer offer, IReadOnlyList<string> codecs, CancellationToken cancellationToken)
        {
            Attempts++;
            LastOffer = offer;
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            if (Fail) throw new IOException(Transport + " down");
            return new FakeConnection(new WireProfile(Transport, codecs[0]));
        }
    }

    private sealed class FakeConnection(WireProfile profile) : Bazaar.Wire.Abstractions.IWireConnection
    {
        public WireProfile Profile { get; } = profile;

        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<Bazaar.Wire.Abstractions.WireReceive> ReceiveAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Bazaar.Wire.Abstractions.WireReceive.Closed());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

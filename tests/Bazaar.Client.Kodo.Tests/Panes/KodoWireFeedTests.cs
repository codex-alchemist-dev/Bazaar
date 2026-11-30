using Bazaar.Client.Kodo.Panes;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Kodo.Wire;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Kodo.Tests.Panes;

public class KodoWireFeedTests
{
    private sealed class NoTransport : IWireTransportFactory
    {
        public ValueTask<IWireConnection> ConnectAsync(CancellationToken cancellationToken) =>
            ValueTask.FromException<IWireConnection>(new InvalidOperationException("offline"));
    }

    private static WireClient Client() =>
        new(new NoTransport(), new JsonWireCodec(), new InMemoryCursorStore(), new WireClientOptions { DeviceId = "d", DeviceClass = "test", ClientBuild = "t" }, TimeProvider.System);

    private static Envelope Event(string type, string? stream, byte[] payload) =>
        new(1, type, EnvelopeKind.Event, null, null, stream, null, DateTimeOffset.UnixEpoch, payload);

    private static byte[] Snapshot(long revision, string state) =>
        KodoWireCodec.EncodeEvent(new KodoStreamEventDto(revision, KodoStreamEventDto.SnapshotType, DateTimeOffset.UnixEpoch, null, new KodoStatusSnapshotDto(KodoStatusSnapshotDto.CurrentSchemaVersion, revision, new KodoStatusDto(state, null, 90, DateTimeOffset.UnixEpoch, []), null, [])));

    [Fact]
    public void A_kodo_event_on_the_kodo_stream_reaches_the_session()
    {
        var session = new KodoStreamSession(new FakeTimeProvider());
        using var feed = new KodoWireFeed(session, Client());

        feed.OnEvent(Event(WireTypes.KodoEvent, WireStreams.Kodo, Snapshot(4, "healthy")));

        Assert.Equal(4, session.Revision);
        Assert.False(session.NeedsSnapshot);
    }

    [Fact]
    public void Other_types_other_streams_and_unreadable_payloads_change_nothing()
    {
        var session = new KodoStreamSession(new FakeTimeProvider());
        using var feed = new KodoWireFeed(session, Client());

        feed.OnEvent(Event("gc.message", WireStreams.Kodo, Snapshot(4, "healthy")));
        feed.OnEvent(Event(WireTypes.KodoEvent, "gc:1", Snapshot(4, "healthy")));
        feed.OnEvent(Event(WireTypes.KodoEvent, WireStreams.Kodo, Encoding.UTF8.GetBytes("not json")));

        Assert.True(session.NeedsSnapshot);
        Assert.Equal(0, session.Revision);
    }

    [Fact]
    public void A_second_feed_on_one_client_is_refused_and_dispose_frees_the_stream()
    {
        var client = Client();
        var session = new KodoStreamSession(new FakeTimeProvider());
        var first = new KodoWireFeed(session, client);

        Assert.Throws<InvalidOperationException>(() => new KodoWireFeed(session, client));
        first.Dispose();
        using var again = new KodoWireFeed(session, client);
    }

    [Fact]
    public void The_module_starts_its_feed_once_and_only_when_a_status_pane_is_opened()
    {
        int starts = 0;
        var module = new KodoLiveSource(new KodoStreamSession(new FakeTimeProvider()), new KodoViewOnlyPermissions(), TimeProvider.System, _ =>
        {
            starts++;
            return null;
        });
        var registry = Bazaar.Client.Panes.Abstractions.PaneRegistry.Compose(KodoPanes.ModulesFor(module));

        Assert.Equal(0, starts);
        registry.Create(new Bazaar.Contracts.Panes.PaneDescriptor(Bazaar.Contracts.Panes.PaneKinds.KodoStatus, "t", string.Empty, System.Text.Json.JsonElement.Parse("{}")));
        registry.Create(new Bazaar.Contracts.Panes.PaneDescriptor(Bazaar.Contracts.Panes.PaneKinds.KodoStatus, "t", string.Empty, System.Text.Json.JsonElement.Parse("{}")));

        Assert.Equal(1, starts);
    }
}

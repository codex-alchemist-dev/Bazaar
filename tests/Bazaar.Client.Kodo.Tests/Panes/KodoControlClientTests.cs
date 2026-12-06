using Bazaar.Client.Kodo.Panes;
using System.Net;
using System.Text;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Kodo.Live;
using Bazaar.Client.Kodo.Wire;
using Bazaar.Contracts.Panes;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Cdax.Kodo.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Client.Kodo.Tests.Panes;

public class KodoControlClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static KodoControlClient Client(Handler handler) => new(() => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8080/") });

    private static HttpResponseMessage Reply(HttpStatusCode status, string code, string message) =>
        new(status) { Content = new StringContent($"{{\"code\":\"{code}\",\"message\":\"{message}\"}}", Encoding.UTF8, "application/json") };

    [Fact]
    public async Task A_202_is_accepted_and_the_request_is_a_post_to_the_wire_name_with_a_fresh_key_each_time_once_the_first_is_accepted()
    {
        var handler = new Handler(_ => Reply(HttpStatusCode.Accepted, "accepted", "Queued"));
        var client = Client(handler);

        var first = await client.SendAsync(KodoControl.RollBack, TestContext.Current.CancellationToken);
        await client.SendAsync(KodoControl.RollBack, TestContext.Current.CancellationToken);

        Assert.True(first.Accepted);
        Assert.Equal("Queued", first.Message);
        Assert.All(handler.Requests, r =>
        {
            Assert.Equal(HttpMethod.Post, r.Method);
            Assert.Equal("/api/kodo/v1/controls/rollback", r.RequestUri!.AbsolutePath);
        });
        var keys = handler.Requests.Select(r => r.Headers.GetValues("Idempotency-Key").Single()).ToList();
        Assert.NotEqual(keys[0], keys[1]);
    }

    [Fact]
    public async Task A_control_the_server_did_not_accept_resends_the_same_key_so_a_pending_approval_can_be_consumed()
    {
        int calls = 0;
        var handler = new Handler(_ => ++calls == 1
            ? Reply(HttpStatusCode.Conflict, "approval_pending", "Waiting for the owner")
            : Reply(HttpStatusCode.Accepted, "accepted", "Queued"));
        var client = Client(handler);

        await client.SendAsync(KodoControl.Restart, TestContext.Current.CancellationToken);
        await client.SendAsync(KodoControl.Restart, TestContext.Current.CancellationToken);
        await client.SendAsync(KodoControl.Restart, TestContext.Current.CancellationToken);

        var keys = handler.Requests.Select(r => r.Headers.GetValues("Idempotency-Key").Single()).ToList();
        Assert.Equal(keys[0], keys[1]);
        Assert.NotEqual(keys[1], keys[2]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "control_not_offered", "Frozen by an incident")]
    [InlineData(HttpStatusCode.NotImplemented, "responder_not_wired", "No Responder is wired")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden", "Not allowed")]
    public async Task Any_other_answer_is_not_accepted_and_carries_the_servers_words(HttpStatusCode status, string code, string message)
    {
        var client = Client(new Handler(_ => Reply(status, code, message)));

        var result = await client.SendAsync(KodoControl.Restart, TestContext.Current.CancellationToken);

        Assert.False(result.Accepted);
        Assert.Equal(message, result.Message);
    }

    [Fact]
    public async Task A_dropped_connection_is_a_result_not_an_exception()
    {
        var client = new KodoControlClient(() => new HttpClient(new Handler(_ => throw new HttpRequestException("down"))) { BaseAddress = new Uri("http://127.0.0.1:8080/") });

        var result = await client.SendAsync(KodoControl.Isolate, TestContext.Current.CancellationToken);

        Assert.False(result.Accepted);
        Assert.Equal("Kodo could not be reached.", result.Message);
    }

    [Fact]
    public void A_snapshot_with_controls_gives_the_session_its_controls_and_unknown_ones_are_dropped()
    {
        var session = new KodoStreamSession(new FakeTimeProvider());
        using var feed = new KodoWireFeed(session, new WireClient(null!, new JsonWireCodec(), new InMemoryCursorStore(), new WireClientOptions { DeviceId = "d", DeviceClass = "t", ClientBuild = "t" }, TimeProvider.System));
        var snapshot = new KodoStatusSnapshotDto(1, 3, new KodoStatusDto("healthy", null, 90, DateTimeOffset.UnixEpoch,
            [new KodoControlDto("restart", true, null), new KodoControlDto("rollback", false, "Frozen"), new KodoControlDto("future-thing", true, null)]), null, []);
        var payload = KodoWireCodec.EncodeEvent(new KodoStreamEventDto(3, KodoStreamEventDto.SnapshotType, DateTimeOffset.UnixEpoch, null, snapshot));

        feed.OnEvent(new Envelope(1, WireTypes.KodoEvent, EnvelopeKind.Event, null, null, WireStreams.Kodo, null, DateTimeOffset.UnixEpoch, payload));

        Assert.Equal([KodoControl.Restart, KodoControl.RollBack], session.Controls.Select(c => c.Control));
        Assert.False(session.Controls[1].Enabled);
        Assert.Equal("Frozen", session.Controls[1].DisabledReason);
    }

    [Fact]
    public async Task The_status_pane_routes_a_requested_control_to_the_client_and_keeps_the_answer()
    {
        var session = new KodoStreamSession(new FakeTimeProvider());
        var handler = new Handler(_ => Reply(HttpStatusCode.Conflict, "control_not_offered", "Frozen by an incident"));
        var module = new KodoLiveSource(session, new KodoAllPermissions(), TimeProvider.System, null, Client(handler));
        var registry = Bazaar.Client.Panes.Abstractions.PaneRegistry.Compose(KodoPanes.ModulesFor(module));
        var pane = (KodoStatusPane)registry.Create(new PaneDescriptor(PaneKinds.KodoStatus, "t", string.Empty, System.Text.Json.JsonElement.Parse("{}")));
        pane.Model!.Controls = [new KodoControlRow(KodoControl.Restart, "Restart", true, null)];
        session.Apply(new KodoFrameWire(1, "snapshot", DateTimeOffset.UnixEpoch, null, new KodoSnapshotWire(1, 1, DateTimeOffset.UnixEpoch, "healthy", "healthy", 90, null, [])));

        Assert.True(pane.Model.RequestControl(KodoControl.Restart));
        for (int i = 0; i < 100 && pane.ControlOutcome is null; i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Single(handler.Requests);
        Assert.Equal("Restart was not run: Frozen by an incident", pane.ControlOutcome);
    }
}

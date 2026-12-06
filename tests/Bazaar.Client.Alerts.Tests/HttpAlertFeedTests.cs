using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Alerts;

namespace Bazaar.Client.Alerts.Tests;

public sealed class HttpAlertFeedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Auth, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            return respond(request);
        }
    }

    private static HttpAlertFeed Feed(StubHandler handler, string? token = "tok") =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => token);

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value, info), Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Lists_alerts_with_the_bearer_credential()
    {
        var alert = AlertsPaneViewModelTests.Dto("red", 3);
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, new[] { alert }, AlertContractsJsonContext.Default.AlertDtoArray));

        var snapshot = await Feed(handler).ListAsync(Ct);

        Assert.Equal(AlertFeedStatus.Available, snapshot.Status);
        Assert.Equal(alert.Id, Assert.Single(snapshot.Alerts).Id);
        Assert.Equal((HttpMethod.Get, "/alerts", "Bearer tok"), (handler.Seen[0].Method, handler.Seen[0].Path, handler.Seen[0].Auth));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, AlertFeedStatus.ModuleAbsent)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AlertFeedStatus.ModuleAbsent)]
    [InlineData(HttpStatusCode.Forbidden, AlertFeedStatus.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized, AlertFeedStatus.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError, AlertFeedStatus.Unreachable)]
    public async Task A_list_failure_maps_to_a_status_instead_of_throwing(HttpStatusCode code, AlertFeedStatus status)
    {
        var snapshot = await Feed(new StubHandler(_ => new HttpResponseMessage(code))).ListAsync(Ct);

        Assert.Equal(status, snapshot.Status);
        Assert.Empty(snapshot.Alerts);
    }

    [Fact]
    public async Task A_dropped_connection_reads_as_unreachable()
    {
        var snapshot = await Feed(new StubHandler(_ => throw new HttpRequestException("down"))).ListAsync(Ct);

        Assert.Equal(AlertFeedStatus.Unreachable, snapshot.Status);
    }

    [Fact]
    public async Task Acknowledge_and_resolve_post_to_their_own_paths_and_return_the_updated_alert()
    {
        var alert = AlertsPaneViewModelTests.Dto("yellow", 2, "acknowledged");
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, alert, AlertContractsJsonContext.Default.AlertDto));
        var feed = Feed(handler);

        var ack = await feed.AcknowledgeAsync(alert.Id, Ct);
        var resolved = await feed.ResolveAsync(alert.Id, Ct);

        Assert.Equal(AlertActionOutcome.Done, ack.Outcome);
        Assert.Equal("acknowledged", ack.Alert!.State);
        Assert.Equal(AlertActionOutcome.Done, resolved.Outcome);
        Assert.Equal([$"/alerts/{alert.Id:D}/acknowledge", $"/alerts/{alert.Id:D}/resolve"], handler.Seen.Select(s => s.Path));
        Assert.All(handler.Seen, s => Assert.Equal(HttpMethod.Post, s.Method));
    }

    [Fact]
    public async Task Snooze_sends_the_end_time_as_json()
    {
        var alert = AlertsPaneViewModelTests.Dto("yellow", 2, "snoozed");
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, alert, AlertContractsJsonContext.Default.AlertDto));
        var until = new DateTimeOffset(2026, 11, 30, 14, 0, 0, TimeSpan.Zero);

        await Feed(handler).SnoozeAsync(alert.Id, until, Ct);

        Assert.Equal($"/alerts/{alert.Id:D}/snooze", handler.Seen[0].Path);
        Assert.Equal(until, JsonSerializer.Deserialize(handler.Seen[0].Body, AlertContractsJsonContext.Default.AlertSnoozeDto)!.Until);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, AlertActionOutcome.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized, AlertActionOutcome.Forbidden)]
    [InlineData(HttpStatusCode.NotFound, AlertActionOutcome.NotFound)]
    [InlineData(HttpStatusCode.Conflict, AlertActionOutcome.Refused)]
    [InlineData(HttpStatusCode.BadRequest, AlertActionOutcome.Refused)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AlertActionOutcome.Unavailable)]
    public async Task An_action_failure_maps_to_an_outcome(HttpStatusCode code, AlertActionOutcome outcome)
    {
        var result = await Feed(new StubHandler(_ => new HttpResponseMessage(code))).AcknowledgeAsync(Guid.NewGuid(), Ct);

        Assert.Equal(outcome, result.Outcome);
        Assert.Null(result.Alert);
    }

    [Fact]
    public async Task No_credential_sends_no_authorization_header()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        await Feed(handler, token: null).ListAsync(Ct);

        Assert.Null(handler.Seen[0].Auth);
    }
}

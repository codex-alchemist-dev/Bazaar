using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Monitor;

namespace Bazaar.Client.SleepWake.Http.Tests;

public class HttpSleepWakeFeedTests
{
    private static readonly MonitorJsonContext _json = MonitorJsonContext.Default;
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Auth, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            return respond(request);
        }
    }

    private static HttpSleepWakeFeed Feed(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => "tok");

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reads_the_snapshot_and_maps_tokens()
    {
        var dto = new SleepSnapshotDto(
            [
                new SleepRowDto("chat", "idle_timeout", "sleeping", _at, _at.AddHours(1), 2, "idle"),
                new SleepRowDto("db", "never", "never_sleeps", null, null, 0, null),
                new SleepRowDto("x", "mystery", "mystery", null, null, 0, null),
            ],
            true,
            _at);
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(dto, _json.SleepSnapshotDto)));

        var read = await Feed(handler).ReadAsync(Ct);

        Assert.Equal(SleepOutcome.Ok, read.Outcome);
        var snapshot = read.Snapshot!;
        Assert.True(snapshot.CanForce);
        Assert.Equal((SleepPolicyKind.IdleTimeout, SleepStateKind.Sleeping, 2), (snapshot.Rows[0].Policy, snapshot.Rows[0].State, snapshot.Rows[0].WakesLastHour));
        Assert.Equal((SleepPolicyKind.Never, SleepStateKind.NeverSleeps), (snapshot.Rows[1].Policy, snapshot.Rows[1].State));
        // An unknown policy is never, so no sleep action is offered that the server might refuse.
        Assert.Equal(SleepPolicyKind.Never, snapshot.Rows[2].Policy);
        Assert.Equal(("/api/sleepwake/v1/state", "Bearer tok"), (handler.Seen[0].Path, handler.Seen[0].Auth));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, SleepOutcome.Denied)]
    [InlineData(HttpStatusCode.NotFound, SleepOutcome.ModuleAbsent)]
    [InlineData(HttpStatusCode.ServiceUnavailable, SleepOutcome.Unavailable)]
    public async Task A_refused_read_is_an_outcome_with_no_snapshot(HttpStatusCode status, SleepOutcome expected)
    {
        var read = await Feed(new StubHandler(_ => new HttpResponseMessage(status))).ReadAsync(Ct);

        Assert.Equal(expected, read.Outcome);
        Assert.Null(read.Snapshot);
    }

    [Fact]
    public async Task Force_wake_posts_the_reason_to_the_service_route()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new SleepActionReplyDto("ok"), _json.SleepActionReplyDto)));

        var result = await Feed(handler).ForceWakeAsync("chat", "deploy check", Ct);

        Assert.Equal(SleepOutcome.Ok, result.Outcome);
        var seen = handler.Seen[0];
        Assert.Equal(HttpMethod.Post, seen.Method);
        Assert.Equal("/api/sleepwake/v1/services/chat/force-wake", seen.Path);
        Assert.Equal("Bearer tok", seen.Auth);
        Assert.Contains("\"reason\":\"deploy check\"", seen.Body);
    }

    [Fact]
    public async Task Sleep_now_uses_its_own_route()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new SleepActionReplyDto("ok"), _json.SleepActionReplyDto)));

        await Feed(handler).SleepNowAsync("chat", "r", Ct);

        Assert.EndsWith("/services/chat/sleep-now", handler.Seen[0].Path);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "refused", SleepOutcome.Refused, "guard veto")]
    [InlineData(HttpStatusCode.Forbidden, "denied", SleepOutcome.Denied, null)]
    [InlineData(HttpStatusCode.BadGateway, "failed", SleepOutcome.Failed, "wake failed")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable", SleepOutcome.Unavailable, null)]
    public async Task An_action_takes_its_outcome_and_reason_from_the_reply_body(HttpStatusCode status, string outcome, SleepOutcome expected, string? reason)
    {
        var handler = new StubHandler(_ => Json(status, JsonSerializer.Serialize(new SleepActionReplyDto(outcome, reason), _json.SleepActionReplyDto)));

        var result = await Feed(handler).SleepNowAsync("chat", "r", Ct);

        Assert.Equal((expected, reason), (result.Outcome, result.Reason));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, SleepOutcome.Denied)]
    [InlineData(HttpStatusCode.OK, SleepOutcome.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, SleepOutcome.Unavailable)]
    public async Task An_action_with_no_readable_body_falls_back_to_the_status_and_never_reports_success(HttpStatusCode status, SleepOutcome expected)
    {
        var handler = new StubHandler(_ => Json(status, "<html>proxy</html>"));

        Assert.Equal(expected, (await Feed(handler).ForceWakeAsync("chat", "r", Ct)).Outcome);
    }

    [Fact]
    public async Task No_connection_is_unavailable_for_a_read_and_an_action()
    {
        var feed = Feed(new StubHandler(_ => throw new HttpRequestException("down")));

        Assert.Equal(SleepOutcome.Unavailable, (await feed.ReadAsync(Ct)).Outcome);
        Assert.Equal(SleepOutcome.Unavailable, (await feed.ForceWakeAsync("chat", "r", Ct)).Outcome);
    }
}

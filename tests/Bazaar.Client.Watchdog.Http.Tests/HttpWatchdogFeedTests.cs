using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Monitor;

namespace Bazaar.Client.Watchdog.Http.Tests;

public class HttpWatchdogFeedTests
{
    private static readonly MonitorJsonContext _json = MonitorJsonContext.Default;
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Path, string? Auth)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
            return Task.FromResult(respond(request));
        }
    }

    private static HttpWatchdogFeed Feed(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => "tok");

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reads_state_and_versions_with_the_bearer_credential()
    {
        var state = new WatchdogStateDto(
            [
                new WatchdogRowDto("chat", "i1", "alive", _at, "1.0", 0, 30, true),
                new WatchdogRowDto("mail", "i2", "unseen", null, "1.0", 0, 60, false),
                new WatchdogRowDto("gc", "i3", "mystery", null, "1.1", 99, 30, false),
            ],
            _at);
        var versions = new WatchdogVersionsDto(new Dictionary<string, IReadOnlyList<string>> { ["chat"] = ["1.0", "1.1"] });
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath == WatchdogRoutes.State
            ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(state, _json.WatchdogStateDto))
            : Json(HttpStatusCode.OK, JsonSerializer.Serialize(versions, _json.WatchdogVersionsDto)));

        var read = await Feed(handler).ReadAsync(Ct);

        Assert.Equal(WatchdogOutcome.Ok, read.Outcome);
        var snapshot = read.Snapshot!;
        Assert.Equal([LivenessKind.Alive, LivenessKind.Unseen, LivenessKind.Silent], snapshot.Rows.Select(r => r.Liveness));
        Assert.True(snapshot.Rows[0].Critical);
        Assert.Equal(["1.0", "1.1"], snapshot.FleetVersions["chat"]);
        Assert.Equal(_at, snapshot.CheckedAt);
        Assert.All(handler.Seen, s => Assert.Equal("Bearer tok", s.Auth));
        Assert.Equal([WatchdogRoutes.State, WatchdogRoutes.Versions], handler.Seen.Select(s => s.Path));
    }

    [Fact]
    public async Task Rows_still_show_when_only_the_versions_read_fails()
    {
        var state = new WatchdogStateDto([new WatchdogRowDto("chat", "i1", "alive", _at, "1.0", 0, 30, false)], _at);
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath == WatchdogRoutes.State
            ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(state, _json.WatchdogStateDto))
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var read = await Feed(handler).ReadAsync(Ct);

        Assert.Equal(WatchdogOutcome.Ok, read.Outcome);
        Assert.Single(read.Snapshot!.Rows);
        Assert.Empty(read.Snapshot.FleetVersions);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, WatchdogOutcome.Denied)]
    [InlineData(HttpStatusCode.NotFound, WatchdogOutcome.ModuleAbsent)]
    [InlineData(HttpStatusCode.ServiceUnavailable, WatchdogOutcome.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, WatchdogOutcome.Unavailable)]
    public async Task A_refused_read_is_an_outcome_with_no_snapshot(HttpStatusCode status, WatchdogOutcome expected)
    {
        var read = await Feed(new StubHandler(_ => new HttpResponseMessage(status))).ReadAsync(Ct);

        Assert.Equal(expected, read.Outcome);
        Assert.Null(read.Snapshot);
    }

    [Fact]
    public async Task No_connection_is_unavailable_not_an_exception()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("down"));

        Assert.Equal(WatchdogOutcome.Unavailable, (await Feed(handler).ReadAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task A_body_that_is_not_json_is_unavailable()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "<html>proxy</html>"));

        Assert.Equal(WatchdogOutcome.Unavailable, (await Feed(handler).ReadAsync(Ct)).Outcome);
    }
}

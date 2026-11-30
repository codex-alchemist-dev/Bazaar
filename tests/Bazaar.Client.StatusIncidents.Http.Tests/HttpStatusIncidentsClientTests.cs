using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.StatusIncidents;

namespace Bazaar.Client.StatusIncidents.Http.Tests;

public class HttpStatusIncidentsClientTests
{
    private static readonly StatusIncidentsContractsJsonContext _json = StatusIncidentsContractsJsonContext.Default;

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

    private static HttpStatusIncidentsClient Client(StubHandler handler, string? token = "tok") =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => token);

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DraftIncidentDto Draft() => new(_id, "Delays", "kodo_suggestion", ["Messaging"], [new DraftUpdateDto(1, "investigating", "We are looking into delays.")]);

    [Fact]
    public async Task Reads_the_overview_with_the_bearer_credential_and_maps_tokens()
    {
        var dto = new StatusOverviewDto(
            [new ComponentLineDto("messaging", "Messaging", "outage", "manual status", true), new ComponentLineDto("x", "X", "mystery", null, false)],
            [Draft()],
            [new MaintenanceLineDto(_id, "Upgrade", _at, _at.AddHours(1), ["Messaging"])],
            [new SinkFreshnessDto("github-pages", _at, 2, "down", true)],
            new StatusRightsDto(true, false, true),
            1200);
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(dto, _json.StatusOverviewDto)));

        var result = await Client(handler).OverviewAsync(Ct);

        Assert.True(result.IsOk);
        var overview = result.Value!;
        Assert.Equal((ComponentStateKind.Outage, true), (overview.Components[0].State, overview.Components[0].Overridden));
        // A state the client does not know is shown as degraded, never operational.
        Assert.Equal(ComponentStateKind.Degraded, overview.Components[1].State);
        Assert.Equal(DraftOrigin.KodoSuggestion, overview.Drafts[0].Origin);
        Assert.Equal((true, false, true), (overview.Rights.CanDraft, overview.Rights.CanPublish, overview.Rights.CanManageComponents));
        Assert.Equal(TimeSpan.FromSeconds(1200), overview.SnapshotValidFor);
        Assert.True(overview.Sinks[0].RetainsHistory);
        Assert.Equal(("/status/overview", "Bearer tok"), (handler.Seen[0].Path, handler.Seen[0].Auth));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, StatusOutcome.Denied)]
    [InlineData(HttpStatusCode.NotFound, StatusOutcome.NotFound)]
    [InlineData(HttpStatusCode.Accepted, StatusOutcome.ApprovalPending)]
    [InlineData(HttpStatusCode.UnprocessableEntity, StatusOutcome.LintBlocked)]
    [InlineData(HttpStatusCode.Conflict, StatusOutcome.Invalid)]
    [InlineData(HttpStatusCode.BadRequest, StatusOutcome.Invalid)]
    [InlineData(HttpStatusCode.ServiceUnavailable, StatusOutcome.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, StatusOutcome.Unavailable)]
    public async Task A_refused_call_is_an_outcome_with_no_value(HttpStatusCode status, StatusOutcome expected)
    {
        var handler = new StubHandler(_ => Json(status, """{"error":"x"}"""));

        var overview = await Client(handler).OverviewAsync(Ct);
        var publish = await Client(handler).PublishAsync(_id, "hash", Ct);

        Assert.Equal(expected, overview.Outcome);
        Assert.Null(overview.Value);
        Assert.Equal(expected, publish.Outcome);
        Assert.False(publish.IsOk);
    }

    [Fact]
    public async Task A_lint_block_carries_the_rule_names()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.UnprocessableEntity, """{"error":"lint_blocked","rules":["agent-name","internal-id"]}"""));

        var result = await Client(handler).PublishAsync(_id, "hash", Ct);

        Assert.Equal(StatusOutcome.LintBlocked, result.Outcome);
        Assert.Equal(["agent-name", "internal-id"], result.Rules);
    }

    [Fact]
    public async Task A_dropped_connection_or_garbage_body_is_unavailable()
    {
        var down = Client(new StubHandler(_ => throw new HttpRequestException("down")));
        var garbage = Client(new StubHandler(_ => Json(HttpStatusCode.OK, "<html>no</html>")));

        Assert.Equal(StatusOutcome.Unavailable, (await down.OverviewAsync(Ct)).Outcome);
        Assert.Equal(StatusOutcome.Unavailable, (await garbage.OverviewAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task Lints_a_message_on_the_incident_route()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new LintReportDto(false, ["agent-name"]), _json.LintReportDto)));

        var result = await Client(handler).LintAsync(_id, "text", Ct);

        Assert.False(result.Value!.Passed);
        Assert.Equal(["agent-name"], result.Value.Rules);
        Assert.Equal((HttpMethod.Post, $"/status/incidents/{_id:D}/lint"), (handler.Seen[0].Method, handler.Seen[0].Path));
        Assert.Contains("\"message\":\"text\"", handler.Seen[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saves_an_update_with_the_phase_token_on_its_seq_route()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(Draft(), _json.DraftIncidentDto)));

        var result = await Client(handler).SaveUpdateAsync(_id, 1, PhaseKind.Identified, "We found it.", Ct);

        Assert.Equal("We are looking into delays.", result.Value!.Updates[0].Message);
        Assert.Equal((HttpMethod.Put, $"/status/incidents/{_id:D}/updates/1"), (handler.Seen[0].Method, handler.Seen[0].Path));
        Assert.Contains("\"phase\":\"identified\"", handler.Seen[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Previews_and_publishes_with_the_hash_the_person_saw()
    {
        var preview = new PublishPreviewDto(_id, "abc123", "Delays\ninvestigating: text", [new DiffLineDto("+", "Delays"), new DiffLineDto(" ", "old")], _at, _at.AddMinutes(20));
        var handler = new StubHandler(r => r.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, JsonSerializer.Serialize(preview, _json.PublishPreviewDto))
            : Json(HttpStatusCode.OK, JsonSerializer.Serialize(Draft(), _json.DraftIncidentDto)));
        var client = Client(handler);

        var shown = await client.PreviewAsync(_id, Ct);
        var published = await client.PublishAsync(_id, shown.Value!.ContentHash, Ct);

        Assert.Equal(['+', ' '], shown.Value.Diff.Select(d => d.Kind));
        Assert.True(published.IsOk);
        Assert.Equal($"/status/incidents/{_id:D}/publish", handler.Seen[1].Path);
        Assert.Contains("\"contentHash\":\"abc123\"", handler.Seen[1].Body, StringComparison.Ordinal);
    }
}

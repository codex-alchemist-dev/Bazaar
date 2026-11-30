using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Support;

namespace Bazaar.Client.Support.Http.Tests;

public class HttpSupportClientTests
{
    private static readonly SupportContractsJsonContext _json = SupportContractsJsonContext.Default;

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

    private static HttpSupportClient Client(StubHandler handler, string? token = "tok") =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => token);

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static readonly DateTimeOffset _at = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private static TicketSummaryDto Row(string status = "open") => new("TKT-0123456789AB", "Cannot sign in", "platform_problem", status, "user:a", "user:b", _at, _at, true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lists_tickets_with_the_bearer_credential_and_maps_tokens_to_the_pane_models()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { Row("in_progress") }, _json.TicketSummaryDtoArray)));

        var result = await Client(handler).ListAsync(Ct);

        Assert.True(result.IsOk);
        var ticket = Assert.Single(result.Value!);
        Assert.Equal((TicketStatus.InProgress, TicketCategory.PlatformProblem, true, "user:b"), (ticket.Status, ticket.Category, ticket.AgentOrigin, ticket.AssignedTo));
        Assert.Equal(("/support/tickets", "Bearer tok"), (handler.Seen[0].Path, handler.Seen[0].Auth));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, SupportOutcome.Denied)]
    [InlineData(HttpStatusCode.NotFound, SupportOutcome.NotFound)]
    [InlineData(HttpStatusCode.BadRequest, SupportOutcome.Refused)]
    [InlineData(HttpStatusCode.Conflict, SupportOutcome.Refused)]
    [InlineData(HttpStatusCode.TooManyRequests, SupportOutcome.Refused)]
    [InlineData(HttpStatusCode.ServiceUnavailable, SupportOutcome.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, SupportOutcome.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, SupportOutcome.Unavailable)]
    public async Task A_failed_call_is_an_outcome_never_an_empty_value_or_an_exception(HttpStatusCode status, SupportOutcome expected)
    {
        var handler = new StubHandler(_ => Json(status, """{"error":"x"}"""));

        var thread = await Client(handler).ThreadAsync("TKT-0123456789AB", Ct);
        var list = await Client(handler).ListAsync(Ct);

        Assert.Equal(expected, thread.Outcome);
        Assert.Null(thread.Value);
        Assert.False(thread.IsOk);
        Assert.Equal(expected, list.Outcome);
        Assert.Null(list.Value);
    }

    [Fact]
    public async Task A_dropped_connection_or_garbage_body_is_unavailable()
    {
        var down = Client(new StubHandler(_ => throw new HttpRequestException("down")));
        var garbage = Client(new StubHandler(_ => Json(HttpStatusCode.OK, "<html>not json</html>")));

        Assert.Equal(SupportOutcome.Unavailable, (await down.AccessAsync(Ct)).Outcome);
        Assert.Equal(SupportOutcome.Unavailable, (await garbage.AccessAsync(Ct)).Outcome);
    }

    [Fact]
    public async Task Reads_a_thread_with_internal_flags_and_link_chips()
    {
        var dto = new TicketThreadDto(
            Row(),
            [new TicketMessageDto(1, "user:a", false, "hello", 1, _at), new TicketMessageDto(2, "user:b", true, "note", 2, _at)],
            [new TicketLinkChipDto("PullRequest", "o/r#1", "A PR", true), new TicketLinkChipDto("Gc", string.Empty, "Linked to something you may not open.", false)]);
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(dto, _json.TicketThreadDto)));

        var result = await Client(handler).ThreadAsync("TKT-0123456789AB", Ct);

        Assert.True(result.IsOk);
        Assert.Equal([false, true], result.Value!.Messages.Select(m => m.Internal));
        Assert.True(result.Value.Messages[1].Edited);
        Assert.Equal([true, false], result.Value.Links.Select(l => l.CanOpen));
        Assert.Equal("/support/tickets/TKT-0123456789AB", handler.Seen[0].Path);
    }

    [Fact]
    public async Task Creates_a_ticket_with_tokens_and_links()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Created, JsonSerializer.Serialize(Row(), _json.TicketSummaryDto)));

        var result = await Client(handler).CreateAsync(new NewTicket(TicketCategory.AccessRequest, "Need access", "Please.", [new TicketLinkRef("Gc", "gc-1")]), Ct);

        Assert.True(result.IsOk);
        var sent = JsonSerializer.Deserialize(handler.Seen[0].Body, _json.NewTicketDto)!;
        Assert.Equal((HttpMethod.Post, "/support/tickets"), (handler.Seen[0].Method, handler.Seen[0].Path));
        Assert.Equal(("access_request", "Need access"), (sent.Category, sent.Subject));
        Assert.Equal("Gc", Assert.Single(sent.Links).Kind);
    }

    [Fact]
    public async Task Posts_status_and_assign_to_their_routes()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("messages", StringComparison.Ordinal)
            ? Json(HttpStatusCode.Created, JsonSerializer.Serialize(new TicketMessageDto(3, "user:b", true, "n", 1, _at), _json.TicketMessageDto))
            : Json(HttpStatusCode.OK, JsonSerializer.Serialize(Row("resolved"), _json.TicketSummaryDto)));
        var client = Client(handler);

        var post = await client.PostAsync("TKT-0123456789AB", "n", true, Ct);
        var status = await client.ChangeStatusAsync("TKT-0123456789AB", TicketStatus.Resolved, Ct);
        var assign = await client.AssignAsync("TKT-0123456789AB", null, Ct);

        Assert.True(post.Value!.Internal);
        Assert.Equal(TicketStatus.Resolved, status.Value!.Status);
        Assert.True(assign.IsOk);
        Assert.Equal(
            ["/support/tickets/TKT-0123456789AB/messages", "/support/tickets/TKT-0123456789AB/status", "/support/tickets/TKT-0123456789AB/assign"],
            handler.Seen.Select(s => s.Path));
        Assert.Contains("\"internal\":true", handler.Seen[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"resolved\"", handler.Seen[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_incidents_are_null_when_unknown_not_an_empty_list()
    {
        var ok = Client(new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new[] { new KnownIncidentDto("Delays", "identified") }, _json.KnownIncidentDtoArray))));
        var none = Client(new StubHandler(_ => Json(HttpStatusCode.OK, "[]")));
        var unavailable = Client(new StubHandler(_ => Json(HttpStatusCode.ServiceUnavailable, """{"error":"unavailable"}""")));

        Assert.Equal([new KnownIncident("Delays", "identified")], await ok.OpenAsync(Ct));
        Assert.Empty((await none.OpenAsync(Ct))!);
        Assert.Null(await unavailable.OpenAsync(Ct));
    }

    [Fact]
    public async Task Sends_no_authorization_header_without_a_credential()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new SupportAccessDto("user:a", true, false), _json.SupportAccessDto)));

        var result = await Client(handler, token: null).AccessAsync(Ct);

        Assert.Equal(new SupportAccess("user:a", true, false), result.Value);
        Assert.Null(handler.Seen[0].Auth);
    }
}

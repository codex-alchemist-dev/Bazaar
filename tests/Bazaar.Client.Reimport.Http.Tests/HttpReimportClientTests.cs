using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Reimport;

namespace Bazaar.Client.Reimport.Http.Tests;

public class HttpReimportClientTests
{
    private static readonly ReimportJsonContext _json = ReimportJsonContext.Default;
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _session = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _conflict = Guid.Parse("22222222-2222-2222-2222-222222222222");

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

    private static HttpReimportClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => "tok");

    private static HttpResponseMessage Reply(HttpStatusCode status, ReimportReplyDto dto) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(dto, _json.ReimportReplyDto), Encoding.UTF8, "application/json") };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ReimportSessionDto Session(int open = 1) => new(_session, "import", "awaiting_review", 3, 2, open, _at);

    private static ReimportSessionViewDto View(string state = "open", string ours = "a", string? choice = null) =>
        new(Session(), [new ReimportConflictDto(_conflict, "agent", "a1", "name", "b", ours, "t", "grp", state, choice, null)]);

    [Fact]
    public async Task Lists_open_sessions_with_the_bearer_credential()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", Sessions: [Session()])));

        var result = await Client(handler).OpenSessionsAsync(Ct);

        Assert.True(result.IsOk);
        Assert.Equal("1 of 2 conflicts resolved", result.Value![0].Progress);
        Assert.Equal(("/api/reimport/v1/sessions", "Bearer tok"), (handler.Seen[0].Path, handler.Seen[0].Auth));
    }

    [Fact]
    public async Task Gets_a_session_and_maps_state_and_choice_tokens()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View("resolved", choice: "keep_ours"))));

        var result = await Client(handler).GetAsync(_session, Ct);

        var item = result.Value!.Conflicts[0];
        Assert.Equal((ConflictState.Resolved, ConflictChoice.KeepOurs), (item.State, item.Choice));
        Assert.Equal($"/api/reimport/v1/sessions/{_session}", handler.Seen[0].Path);
    }

    [Fact]
    public async Task An_unknown_conflict_state_is_open_so_a_person_still_decides_it()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View("mystery"))));

        var result = await Client(handler).GetAsync(_session, Ct);

        Assert.Equal(ConflictState.Open, result.Value!.Conflicts[0].State);
        Assert.True(result.Value.Conflicts[0].NeedsDecision);
    }

    [Fact]
    public async Task Decide_posts_to_the_session_the_conflict_was_shown_in()
    {
        var handler = new StubHandler(r => r.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View()))
            : Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View("resolved", choice: "manual_value"))));
        var client = Client(handler);
        await client.GetAsync(_session, Ct);

        var result = await client.DecideAsync(_conflict, ConflictChoice.ManualValue, "mine", "a", Ct);

        Assert.True(result.IsOk);
        var post = handler.Seen[1];
        Assert.Equal((HttpMethod.Post, $"/api/reimport/v1/sessions/{_session}/conflicts/{_conflict}/decide"), (post.Method, post.Path));
        Assert.Contains("\"choice\":\"manual_value\"", post.Body);
        Assert.Contains("\"manualValue\":\"mine\"", post.Body);
        Assert.Contains("\"observedOurs\":\"a\"", post.Body);
    }

    [Fact]
    public async Task Group_decide_posts_the_reviewed_set_to_the_group_route()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View("resolved", choice: "keep_ours"))));

        var result = await Client(handler).DecideGroupAsync(_session, "card-1", ConflictChoice.KeepOurs, [_conflict], Ct);

        Assert.True(result.IsOk);
        var post = handler.Seen[0];
        Assert.Equal((HttpMethod.Post, $"/api/reimport/v1/sessions/{_session}/decide-group"), (post.Method, post.Path));
        Assert.Contains("\"groupKey\":\"card-1\"", post.Body);
        Assert.Contains("\"choice\":\"keep_ours\"", post.Body);
        Assert.Contains(_conflict.ToString(), post.Body);
    }

    [Fact]
    public async Task Group_decide_never_sends_a_manual_value()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View())));

        var result = await Client(handler).DecideGroupAsync(_session, "card-1", ConflictChoice.ManualValue, [_conflict], Ct);

        Assert.Equal(ReimportOutcome.Refused, result.Outcome);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task Decide_finds_the_session_through_the_open_sessions_when_it_was_not_shown_here()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath switch
        {
            "/api/reimport/v1/sessions" => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", Sessions: [Session()])),
            var p when p.EndsWith("/decide", StringComparison.Ordinal) => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View("resolved"))),
            _ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View())),
        });

        var result = await Client(handler).DecideAsync(_conflict, ConflictChoice.TakeTheirs, null, "a", Ct);

        Assert.True(result.IsOk);
        Assert.EndsWith("/decide", handler.Seen[^1].Path);
    }

    [Fact]
    public async Task Decide_for_a_conflict_no_open_session_holds_is_not_found_and_posts_nothing()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", Sessions: [])));

        var result = await Client(handler).DecideAsync(_conflict, ConflictChoice.KeepOurs, null, null, Ct);

        Assert.Equal(ReimportOutcome.NotFound, result.Outcome);
        Assert.DoesNotContain(handler.Seen, s => s.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task A_stale_decide_returns_the_fresh_session_so_the_new_ours_shows()
    {
        var handler = new StubHandler(r => r.Method == HttpMethod.Get
            ? Reply(HttpStatusCode.OK, new ReimportReplyDto("ok", View()))
            : Reply(HttpStatusCode.Conflict, new ReimportReplyDto("stale", View("stale", ours: "changed"), Detail: "ours_changed")));
        var client = Client(handler);
        await client.GetAsync(_session, Ct);

        var result = await client.DecideAsync(_conflict, ConflictChoice.KeepOurs, null, "a", Ct);

        Assert.Equal(ReimportOutcome.Stale, result.Outcome);
        Assert.False(result.IsOk);
        Assert.Equal(("changed", ConflictState.Stale), (result.Value!.Conflicts[0].Ours, result.Value.Conflicts[0].State));
    }

    [Fact]
    public async Task Commit_posts_to_the_commit_route_and_a_refusal_keeps_the_view()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.Conflict, new ReimportReplyDto("refused", View(), Detail: "conflicts_undecided")));

        var result = await Client(handler).CommitAsync(_session, Ct);

        Assert.Equal(ReimportOutcome.Refused, result.Outcome);
        Assert.NotNull(result.Value);
        Assert.Equal((HttpMethod.Post, $"/api/reimport/v1/sessions/{_session}/commit"), (handler.Seen[0].Method, handler.Seen[0].Path));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "denied", ReimportOutcome.Denied)]
    [InlineData(HttpStatusCode.NotFound, "not_found", ReimportOutcome.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "unavailable", ReimportOutcome.Unavailable)]
    public async Task A_refused_read_is_an_outcome_from_the_body(HttpStatusCode status, string outcome, ReimportOutcome expected)
    {
        var result = await Client(new StubHandler(_ => Reply(status, new ReimportReplyDto(outcome)))).GetAsync(_session, Ct);

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, ReimportOutcome.Denied)]
    [InlineData(HttpStatusCode.NotFound, ReimportOutcome.NotFound)]
    [InlineData(HttpStatusCode.OK, ReimportOutcome.Unavailable)]
    [InlineData(HttpStatusCode.BadGateway, ReimportOutcome.Unavailable)]
    public async Task With_no_readable_body_the_status_decides_and_ok_is_never_assumed(HttpStatusCode status, ReimportOutcome expected)
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(status) { Content = new StringContent("<html/>", Encoding.UTF8, "application/json") });

        Assert.Equal(expected, (await Client(handler).GetAsync(_session, Ct)).Outcome);
    }

    [Fact]
    public async Task An_ok_reply_without_the_payload_is_unavailable()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new ReimportReplyDto("ok")));

        Assert.Equal(ReimportOutcome.Unavailable, (await Client(handler).GetAsync(_session, Ct)).Outcome);
    }

    [Fact]
    public async Task No_connection_is_unavailable_not_an_exception()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("down"));

        Assert.Equal(ReimportOutcome.Unavailable, (await Client(handler).OpenSessionsAsync(Ct)).Outcome);
    }
}

using System.Net;
using System.Text;

namespace Bazaar.Client.MemoryInbox.Tests;

public sealed class HttpMemoryInboxClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body, string? Auth)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request.Method.Method, request.RequestUri!.PathAndQuery, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization?.ToString()));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) => new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static (HttpMemoryInboxClient Client, Handler Handler) Client(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new Handler(respond);
        return (new HttpMemoryInboxClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, () => "tok"), handler);
    }

    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_sends_the_filters_and_the_bearer_and_reads_the_rows()
    {
        var id = Guid.NewGuid();
        var (client, handler) = Client(_ => Json(HttpStatusCode.OK, $$"""{"items":[{"id":"{{id}}","agentId":"a1","op":"rewrite","kind":"patch","path":"agents/a1/memory/semantic/x.md","title":"T","status":"pending","tainted":true,"reason":"r","createdAt":"2026-12-12T10:00:00+00:00","decidedBy":null,"decisionNote":null}]}"""));

        var result = await client.ListAsync("a 1", "pending", 500, _ct);

        Assert.True(result.IsOk);
        var item = Assert.Single(result.Value!);
        Assert.Equal(id, item.Id);
        Assert.True(item.Tainted);
        Assert.True(item.IsPending);
        Assert.Equal("/memory/inbox?limit=200&agent=a%201&status=pending", handler.Seen[0].Url);
        Assert.Equal("Bearer tok", handler.Seen[0].Auth);
    }

    [Fact]
    public async Task Detail_carries_the_proposed_and_the_current_text()
    {
        var id = Guid.NewGuid();
        var (client, _) = Client(_ => Json(HttpStatusCode.OK, $$"""{"item":{"id":"{{id}}","agentId":"a","op":"create","kind":"failure_lesson","path":"p","title":"T","status":"pending","tainted":false,"reason":"","createdAt":"2026-12-12T10:00:00+00:00"},"proposedText":"new","currentText":null,"label":"untrusted"}"""));
        var result = await client.GetAsync(id, _ct);
        Assert.True(result.IsOk);
        Assert.Equal("new", result.Value!.ProposedText);
        Assert.Null(result.Value.CurrentText);
        Assert.Equal("failure_lesson", result.Value.Item.Kind);
    }

    [Theory]
    [InlineData(404, "{\"error\":\"not_found\"}", InboxCallStatus.NotFound)]
    [InlineData(404, "", InboxCallStatus.NotServed)]
    [InlineData(409, "{\"error\":\"stale\"}", InboxCallStatus.Stale)]
    [InlineData(409, "{\"error\":\"not_pending\"}", InboxCallStatus.NotPending)]
    [InlineData(403, "{\"error\":\"forbidden\"}", InboxCallStatus.NotOwner)]
    [InlineData(502, "{\"error\":\"commit_failed\"}", InboxCallStatus.CommitFailed)]
    [InlineData(503, "{\"error\":\"unavailable\"}", InboxCallStatus.Unavailable)]
    public async Task Promote_maps_the_servers_refusals(int code, string body, InboxCallStatus expected)
    {
        var (client, handler) = Client(_ => body.Length == 0 ? new HttpResponseMessage((HttpStatusCode)code) : Json((HttpStatusCode)code, body));
        var status = await client.PromoteAsync(Guid.NewGuid(), "T2", _ct);
        Assert.Equal(expected, status);
        Assert.Equal("{\"tier\":\"T2\"}", handler.Seen[0].Body);
    }

    [Fact]
    public async Task Reject_sends_the_reason_or_null_and_a_done_answer_is_ok()
    {
        var (client, handler) = Client(_ => Json(HttpStatusCode.OK, "{\"outcome\":\"done\"}"));
        Assert.Equal(InboxCallStatus.Ok, await client.RejectAsync(Guid.NewGuid(), "  nope ", _ct));
        Assert.Equal(InboxCallStatus.Ok, await client.RejectAsync(Guid.NewGuid(), "   ", _ct));
        Assert.Equal("{\"reason\":\"nope\"}", handler.Seen[0].Body);
        Assert.Equal("{\"reason\":null}", handler.Seen[1].Body);
    }

    [Theory]
    [InlineData(200, "{\"status\":\"erased\",\"notes\":4,\"inboxItems\":2,\"skipped\":0,\"commitSha\":\"abc\"}", InboxCallStatus.Ok, 4)]
    [InlineData(409, "{\"status\":\"held\",\"notes\":0,\"inboxItems\":0,\"skipped\":0,\"detail\":\"hold h1\"}", InboxCallStatus.Held, 0)]
    [InlineData(409, "{\"status\":\"toomany\",\"notes\":600,\"inboxItems\":0,\"skipped\":0}", InboxCallStatus.TooMany, 600)]
    [InlineData(400, "{\"status\":\"badorder\",\"notes\":0,\"inboxItems\":0,\"skipped\":0}", InboxCallStatus.BadRequest, 0)]
    [InlineData(502, "{\"status\":\"commitfailed\",\"notes\":0,\"inboxItems\":0,\"skipped\":0}", InboxCallStatus.CommitFailed, 0)]
    [InlineData(403, "{\"error\":\"forbidden\"}", InboxCallStatus.NotOwner, 0)]
    [InlineData(400, "{\"error\":\"bad_request\",\"detail\":\"agentId is required\"}", InboxCallStatus.BadRequest, 0)]
    public async Task Erase_maps_every_answer_the_server_gives(int code, string body, InboxCallStatus expected, int notes)
    {
        var (client, handler) = Client(_ => Json((HttpStatusCode)code, body));
        var outcome = await client.EraseAsync(new EraseOrderInput("agent-1", ["a/b.md"], null, false), _ct);
        Assert.Equal(expected, outcome.Status);
        Assert.Equal(notes, outcome.Notes);
        Assert.Equal("{\"agentId\":\"agent-1\",\"paths\":[\"a/b.md\"],\"episodesBefore\":null,\"all\":null}", handler.Seen[0].Body);
    }

    [Fact]
    public async Task Erase_sends_the_date_as_yyyy_MM_dd_and_all_as_true()
    {
        var (client, handler) = Client(_ => Json(HttpStatusCode.OK, "{\"status\":\"erased\",\"notes\":1,\"inboxItems\":0,\"skipped\":0}"));
        await client.EraseAsync(new EraseOrderInput("a", null, new DateOnly(2026, 12, 1), false), _ct);
        await client.EraseAsync(new EraseOrderInput("a", null, null, true), _ct);
        Assert.Contains("\"episodesBefore\":\"2026-12-01\"", handler.Seen[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"all\":true", handler.Seen[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_transport_failure_is_unavailable_and_nothing_is_retried()
    {
        var calls = 0;
        var (client, _) = Client(_ =>
        {
            calls++;
            throw new HttpRequestException("down");
        });
        Assert.Equal(InboxCallStatus.Unavailable, await client.PromoteAsync(Guid.NewGuid(), "T2", _ct));
        Assert.Equal(1, calls);
    }
}

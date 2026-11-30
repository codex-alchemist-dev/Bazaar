using System.Net;
using System.Text;

namespace Bazaar.Server.IssueFiler.Sinks.GitHub.Tests;

public class SinkTests
{
    private static readonly SinkTarget _target = new(IssueGitHubSink.Id, "acme/repo");
    private static readonly SinkRef _ref = new(IssueGitHubSink.Id, "acme/repo", "7", null);
    private static readonly RenderedIssue _issue = new("Incident: vault down", "<!-- bazaar-issue-fp: fp1 -->\nbody", "<!-- bazaar-issue-fp: fp1 -->", ["bazaar-auto"]);

    private static (IssueGitHubSink Sink, FakeHandler Handler) Make(params Func<HttpRequestMessage, HttpResponseMessage>[] replies)
    {
        var handler = new FakeHandler(replies);
        return (new IssueGitHubSink(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.test/") }, new FixedToken()), handler);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Create_posts_title_body_and_labels_and_returns_the_number_and_url()
    {
        var (sink, handler) = Make(_ => Json(HttpStatusCode.Created, """{"number":42,"html_url":"https://github.test/acme/repo/issues/42"}"""));

        var result = await sink.CreateAsync(_target, _issue, TestContext.Current.CancellationToken);

        Assert.True(result.Ok);
        Assert.Equal("42", result.Ref!.ExternalId);
        Assert.Equal("https://github.test/acme/repo/issues/42", result.Ref.Url);
        var sent = handler.Requests.Single();
        Assert.Equal("repos/acme/repo/issues", sent.Path);
        Assert.Contains("\"labels\":[\"bazaar-auto\"]", sent.Body);
        Assert.Equal("Bearer test-token", sent.Authorization);
        Assert.Equal(IssueGitHubSink.ApiVersion, sent.ApiVersion);
    }

    [Fact]
    public async Task Comment_reopen_and_close_use_the_right_calls()
    {
        var (sink, handler) = Make(_ => Json(HttpStatusCode.OK, "{}"), _ => Json(HttpStatusCode.OK, "{}"), _ => Json(HttpStatusCode.OK, "{}"), _ => Json(HttpStatusCode.OK, "{}"));
        var ct = TestContext.Current.CancellationToken;

        Assert.True((await sink.CommentAsync(_ref, "hello", ct)).Ok);
        Assert.True((await sink.ReopenAsync(_ref, "back", ct)).Ok);
        Assert.True((await sink.CloseAsync(_ref, CloseReason.Fixed, null, ct)).Ok);

        Assert.Equal(["POST repos/acme/repo/issues/7/comments", "PATCH repos/acme/repo/issues/7", "POST repos/acme/repo/issues/7/comments", "PATCH repos/acme/repo/issues/7"],
            handler.Requests.Select(r => $"{r.Method} {r.Path}"));
        Assert.Contains("\"state\":\"open\"", handler.Requests[1].Body);
        Assert.Contains("\"state_reason\":\"completed\"", handler.Requests[3].Body);
    }

    [Fact]
    public async Task Failures_are_data_with_the_right_retry_flag()
    {
        var ct = TestContext.Current.CancellationToken;
        var cases = new (HttpStatusCode Status, string Code, bool Retryable)[]
        {
            (HttpStatusCode.TooManyRequests, "rate_limited", true),
            (HttpStatusCode.InternalServerError, "server_error", true),
            (HttpStatusCode.NotFound, "not_found", false),
            (HttpStatusCode.UnprocessableEntity, "invalid", false),
            (HttpStatusCode.Forbidden, "forbidden", false),
        };

        foreach (var (status, code, retryable) in cases)
        {
            var (sink, _) = Make(_ => new HttpResponseMessage(status));
            var result = await sink.CommentAsync(_ref, "x", ct);

            Assert.False(result.Ok);
            Assert.Equal(code, result.Failure!.Code);
            Assert.Equal(retryable, result.Failure.Retryable);
        }
    }

    [Fact]
    public async Task A_403_with_retry_after_is_a_retryable_rate_limit_with_the_delay()
    {
        var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
        var (sink, _) = Make(_ => response);

        var result = await sink.CommentAsync(_ref, "x", TestContext.Current.CancellationToken);

        Assert.Equal("rate_limited", result.Failure!.Code);
        Assert.Equal(TimeSpan.FromSeconds(90), result.Failure.RetryAfter);
    }

    [Fact]
    public async Task A_network_error_and_a_token_failure_are_retryable_failures_not_exceptions()
    {
        var ct = TestContext.Current.CancellationToken;
        var down = new IssueGitHubSink(new HttpClient(new FakeHandler([_ => throw new HttpRequestException("down")])) { BaseAddress = new Uri("https://api.github.test/") }, new FixedToken());
        var noToken = new IssueGitHubSink(new HttpClient(new FakeHandler([])) { BaseAddress = new Uri("https://api.github.test/") }, new ThrowingToken());

        var network = await down.CommentAsync(_ref, "x", ct);
        var token = await noToken.CommentAsync(_ref, "x", ct);

        Assert.Equal("network", network.Failure!.Code);
        Assert.True(network.Failure.Retryable);
        Assert.Equal("token_unavailable", token.Failure!.Code);
        Assert.True(token.Failure.Retryable);
    }

    [Fact]
    public async Task A_bad_destination_or_issue_id_is_refused_without_a_request()
    {
        var (sink, handler) = Make();
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("bad_destination", (await sink.CreateAsync(new SinkTarget(IssueGitHubSink.Id, "../x"), _issue, ct)).Failure!.Code);
        Assert.Equal("bad_destination", (await sink.CommentAsync(_ref with { ExternalId = "7/../8" }, "x", ct)).Failure!.Code);
        Assert.Equal("bad_destination", (await sink.CommentAsync(_ref with { Destination = "a/b/c" }, "x", ct)).Failure!.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Find_by_marker_returns_the_first_hit_or_null()
    {
        var (sink, handler) = Make(
            _ => Json(HttpStatusCode.OK, """{"items":[{"number":9,"html_url":"https://github.test/i/9"}]}"""),
            _ => Json(HttpStatusCode.OK, """{"items":[]}"""));
        var ct = TestContext.Current.CancellationToken;

        var hit = await sink.FindByMarkerAsync(_target, "<!-- bazaar-issue-fp: fp1 -->", ct);
        var miss = await sink.FindByMarkerAsync(_target, "<!-- bazaar-issue-fp: other -->", ct);

        Assert.Equal("9", hit!.ExternalId);
        Assert.Null(miss);
        Assert.Contains("bazaar-issue-fp%3A%20fp1", handler.Requests[0].Path + handler.Requests[0].Query);
    }

    [Fact]
    public async Task Read_state_reports_open_closed_deleted_and_linked_fix_prs()
    {
        var ct = TestContext.Current.CancellationToken;
        var (open, _) = Make(
            _ => Json(HttpStatusCode.OK, """{"state":"open"}"""),
            _ => Json(HttpStatusCode.OK, """[{"event":"cross-referenced","source":{"issue":{"number":55,"pull_request":{}}}},{"event":"labeled"},{"event":"cross-referenced","source":{"issue":{"number":56}}}]"""));
        var (closed, _) = Make(_ => Json(HttpStatusCode.OK, """{"state":"closed"}"""), _ => Json(HttpStatusCode.OK, "[]"));
        var (gone, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var a = await open.ReadStateAsync(_ref, ct);
        var b = await closed.ReadStateAsync(_ref, ct);
        var c = await gone.ReadStateAsync(_ref, ct);

        Assert.True(a.Open);
        Assert.Equal(["55"], a.LinkedFixes);
        Assert.False(b.Open);
        Assert.False(b.Deleted);
        Assert.True(c.Deleted);
    }

    [Fact]
    public async Task Read_state_throws_on_a_rate_limit_instead_of_guessing_a_state()
    {
        var (sink, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        await Assert.ThrowsAsync<HttpRequestException>(async () => await sink.ReadStateAsync(_ref, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_sink_advertises_every_capability()
    {
        var (sink, _) = Make();

        Assert.Equal(IssueGitHubSink.Id, sink.SinkId);
        Assert.Equal(
            IssueSinkCapabilities.Create | IssueSinkCapabilities.Comment | IssueSinkCapabilities.Close | IssueSinkCapabilities.Reopen | IssueSinkCapabilities.FindByMarker | IssueSinkCapabilities.ReadState,
            sink.Capabilities);
    }

    [Fact]
    public void The_component_is_an_optional_provider_that_depends_on_the_issue_filer_and_registers_a_sink_without_a_token_source()
    {
        var manifest = IssueFilerSinkGitHubComponent.ManifestDefinition;
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new IssueFilerSinkGitHubComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());

        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["issue-filer"], manifest.DependsOn);
        Assert.Contains(services, d => d.ServiceType == typeof(IIssueSink));
    }

    private sealed record Seen(string Method, string Path, string Query, string Body, string? Authorization, string? ApiVersion);

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        private int _next;

        public List<Seen> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Seen(
                request.Method.Method,
                request.RequestUri!.AbsolutePath.TrimStart('/'),
                request.RequestUri.Query,
                body,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("X-GitHub-Api-Version", out var v) ? v.First() : null));
            return replies[Math.Min(_next++, replies.Length - 1)](request);
        }
    }

    private sealed class FixedToken : IIssueGitHubTokenSource
    {
        public ValueTask<string> GetTokenAsync(string destination, CancellationToken ct) => ValueTask.FromResult("test-token");
    }

    private sealed class ThrowingToken : IIssueGitHubTokenSource
    {
        public ValueTask<string> GetTokenAsync(string destination, CancellationToken ct) => throw new InvalidOperationException("no key");
    }
}

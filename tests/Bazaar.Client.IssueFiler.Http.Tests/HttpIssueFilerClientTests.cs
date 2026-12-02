using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.IssueFiler;

namespace Bazaar.Client.IssueFiler.Http.Tests;

public class HttpIssueFilerClientTests
{
    private static readonly IssueFilerJsonContext _json = IssueFilerJsonContext.Default;
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid _hold = Guid.Parse("33333333-3333-3333-3333-333333333333");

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

    private static HttpIssueFilerClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => "tok");

    private static HttpResponseMessage Reply(HttpStatusCode status, IssueFilerReplyDto dto) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(dto, _json.IssueFilerReplyDto), Encoding.UTF8, "application/json") };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IssueHoldDto Hold() =>
        new(_hold, "Crash in parser", "Redacted body\nline two", ["bug", "auto"], "crash", "install", "main", "consent_ask", _at, _at.AddDays(7));

    [Fact]
    public async Task Lists_holds_with_the_bearer_credential_and_maps_every_field()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new IssueFilerReplyDto("ok", [Hold()])));

        var result = await Client(handler).ListHoldsAsync(Ct);

        Assert.Equal(IssueFilerOutcome.Ok, result.Outcome);
        var hold = Assert.Single(result.Holds!);
        Assert.Equal((_hold, "Crash in parser"), (hold.HoldId, hold.Title));
        Assert.Equal("Redacted body\nline two", hold.Body);
        Assert.Equal(["bug", "auto"], hold.Labels);
        Assert.Equal(("consent_ask", _at.AddDays(7)), (hold.Reason, hold.ExpiresAt));
        Assert.Equal((HttpMethod.Get, "/api/issuefiler/v1/holds", "Bearer tok"), (handler.Seen[0].Method, handler.Seen[0].Path, handler.Seen[0].Auth));
    }

    [Fact]
    public async Task A_404_without_a_body_on_the_list_route_means_not_installed()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await Client(handler).ListHoldsAsync(Ct);

        Assert.Equal(IssueFilerOutcome.NotFound, result.Outcome);
    }

    [Fact]
    public async Task An_ok_listing_with_no_list_is_unavailable_not_an_empty_queue()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new IssueFilerReplyDto("ok")));

        Assert.Equal(IssueFilerOutcome.Unavailable, (await Client(handler).ListHoldsAsync(Ct)).Outcome);
    }

    [Theory]
    [InlineData("filed", HttpStatusCode.OK, IssueFilerOutcome.Filed)]
    [InlineData("adopted", HttpStatusCode.OK, IssueFilerOutcome.Adopted)]
    [InlineData("deferred", HttpStatusCode.TooManyRequests, IssueFilerOutcome.Deferred)]
    [InlineData("failed", HttpStatusCode.BadGateway, IssueFilerOutcome.Failed)]
    [InlineData("denied", HttpStatusCode.Forbidden, IssueFilerOutcome.Denied)]
    [InlineData("not_found", HttpStatusCode.NotFound, IssueFilerOutcome.NotFound)]
    [InlineData("unavailable", HttpStatusCode.ServiceUnavailable, IssueFilerOutcome.Unavailable)]
    [InlineData("something_new", HttpStatusCode.OK, IssueFilerOutcome.Unavailable)]
    public async Task Approve_posts_to_the_hold_without_a_body_and_takes_the_outcome_from_the_reply(string name, HttpStatusCode status, IssueFilerOutcome expected)
    {
        var handler = new StubHandler(_ => Reply(status, new IssueFilerReplyDto(name, Detail: "why")));

        var result = await Client(handler).ApproveAsync(_hold, Ct);

        Assert.Equal((expected, "why"), (result.Outcome, result.Detail));
        Assert.Equal((HttpMethod.Post, $"/api/issuefiler/v1/holds/{_hold}/approve", string.Empty), (handler.Seen[0].Method, handler.Seen[0].Path, handler.Seen[0].Body));
    }

    [Fact]
    public async Task Reject_posts_to_the_reject_route()
    {
        var handler = new StubHandler(_ => Reply(HttpStatusCode.OK, new IssueFilerReplyDto("rejected")));

        var result = await Client(handler).RejectAsync(_hold, Ct);

        Assert.Equal(IssueFilerOutcome.Rejected, result.Outcome);
        Assert.Equal($"/api/issuefiler/v1/holds/{_hold}/reject", handler.Seen[0].Path);
    }

    [Fact]
    public async Task A_reply_that_is_not_json_falls_back_to_the_status()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<html>no</html>") });

        Assert.Equal(IssueFilerOutcome.Denied, (await Client(handler).ApproveAsync(_hold, Ct)).Outcome);
    }

    [Fact]
    public async Task A_network_failure_is_unavailable_and_never_throws()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("down"));

        Assert.Equal(IssueFilerOutcome.Unavailable, (await Client(handler).ListHoldsAsync(Ct)).Outcome);
    }
}

using System.Net;
using System.Text;
using Bazaar.Client.Approvals.Broker;

namespace Bazaar.Client.Approvals.Http.Tests;

public class HttpBrokerCardsClientTests
{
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

    private static HttpBrokerCardsClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => "tok");

    private static GrantScopeDetails Grant() =>
        new("charles", "github", "githubapp", 42, ["bazaar"], [new("contents", "write")]);

    private static StubHandler Status(HttpStatusCode code) => new(_ => new HttpResponseMessage(code));

    [Fact]
    public async Task Apply_posts_the_approval_and_the_grant()
    {
        var handler = Status(HttpStatusCode.NoContent);
        var id = Guid.NewGuid();

        var result = await Client(handler).ApplyAsync(id, Grant(), CancellationToken.None);

        Assert.Equal(GrantApplyResult.Granted, result);
        var seen = Assert.Single(handler.Seen);
        Assert.Equal(("/credential-broker/grants/apply", "Bearer tok"), (seen.Path, seen.Auth));
        Assert.Contains($"\"approvalId\":\"{id:D}\"", seen.Body);
        Assert.Contains("\"credentialKind\":\"githubapp\"", seen.Body);
        Assert.Contains("\"installationId\":42", seen.Body);
        Assert.Contains("\"repositories\":[\"bazaar\"]", seen.Body);
        Assert.Contains("\"permissions\":{\"contents\":\"write\"}", seen.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, GrantApplyResult.Invalid)]
    [InlineData(HttpStatusCode.Forbidden, GrantApplyResult.Refused)]
    [InlineData(HttpStatusCode.NotFound, GrantApplyResult.NotFound)]
    [InlineData(HttpStatusCode.Conflict, GrantApplyResult.AlreadyUsed)]
    [InlineData(HttpStatusCode.Gone, GrantApplyResult.Expired)]
    [InlineData(HttpStatusCode.ServiceUnavailable, GrantApplyResult.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, GrantApplyResult.Unavailable)]
    public async Task Apply_maps_status_codes(HttpStatusCode code, GrantApplyResult expected) =>
        Assert.Equal(expected, await Client(Status(code)).ApplyAsync(Guid.NewGuid(), Grant(), CancellationToken.None));

    [Fact]
    public async Task Lists_pending_agents()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"agents\":[\"a\",\"b\"]}", Encoding.UTF8, "application/json") });

        var agents = await Client(handler).ListPendingAsync(CancellationToken.None);

        Assert.Equal(["a", "b"], agents);
        Assert.Equal((HttpMethod.Get, "/api/broker/v1/rotation/github-app-key/pending"), (handler.Seen[0].Method, handler.Seen[0].Path));
    }

    [Fact]
    public async Task A_forbidden_list_throws_with_the_status_code()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(async () => await Client(Status(HttpStatusCode.Forbidden)).ListPendingAsync(CancellationToken.None));
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task Upload_posts_the_pem_in_the_body_only_and_escapes_the_agent_id()
    {
        var handler = Status(HttpStatusCode.OK);

        var result = await Client(handler).UploadAsync("a b/c", "-----BEGIN PRIVATE KEY-----\nSECRET\n-----END PRIVATE KEY-----", CancellationToken.None);

        Assert.Equal(KeyUploadResult.Stored, result);
        var seen = Assert.Single(handler.Seen);
        Assert.Equal("/api/broker/v1/rotation/github-app-key/a%20b%2Fc", seen.Path);
        Assert.DoesNotContain("SECRET", seen.Path);
        Assert.Contains("\"privateKeyPem\":\"-----BEGIN PRIVATE KEY-----\\nSECRET", seen.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, KeyUploadResult.InvalidKey)]
    [InlineData(HttpStatusCode.Conflict, KeyUploadResult.KeyUnchanged)]
    [InlineData(HttpStatusCode.NotFound, KeyUploadResult.NotPending)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, KeyUploadResult.TooLarge)]
    [InlineData(HttpStatusCode.Forbidden, KeyUploadResult.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable, KeyUploadResult.Unavailable)]
    [InlineData(HttpStatusCode.BadGateway, KeyUploadResult.Failed)]
    public async Task Upload_maps_status_codes(HttpStatusCode code, KeyUploadResult expected) =>
        Assert.Equal(expected, await Client(Status(code)).UploadAsync("charles", "pem", CancellationToken.None));
}

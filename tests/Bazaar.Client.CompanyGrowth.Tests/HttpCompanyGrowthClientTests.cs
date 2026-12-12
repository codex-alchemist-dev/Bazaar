using System.Net;
using System.Text;
using System.Text.Json;

namespace Bazaar.Client.CompanyGrowth.Tests;

public sealed class HttpCompanyGrowthClientTests
{
    private static HttpCompanyGrowthClient Client(Handler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }, () => "tok");

    [Fact]
    public async Task A_hire_posts_the_manifest_with_the_bearer_and_reads_201()
    {
        var handler = new Handler(HttpStatusCode.Created, """{"status":"hired","templateId":"ada","version":2,"agentId":"11111111-1111-1111-1111-111111111111"}""");
        var outcome = await Client(handler).AddAgentAsync(new AddAgentInput("Ada", "p", " Reviewer ", ["read"], []), TestContext.Current.CancellationToken);

        Assert.Equal(new AddAgentOutcome(AddAgentStatus.Hired, "ada", 2, "11111111-1111-1111-1111-111111111111"), outcome);
        Assert.Equal("/company/agents", handler.Path);
        Assert.Equal("Bearer tok", handler.Authorization);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("Ada", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("read", body.RootElement.GetProperty("tools")[0].GetString());
        Assert.False(body.RootElement.TryGetProperty("models", out var models) && models.ValueKind != JsonValueKind.Null);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted, AddAgentStatus.AwaitingToolGrant)]
    [InlineData(HttpStatusCode.BadRequest, AddAgentStatus.Invalid)]
    [InlineData(HttpStatusCode.Forbidden, AddAgentStatus.NotOwner)]
    [InlineData(HttpStatusCode.Conflict, AddAgentStatus.Refused)]
    [InlineData(HttpStatusCode.ServiceUnavailable, AddAgentStatus.Unavailable)]
    public async Task Each_status_maps_to_one_outcome(HttpStatusCode code, AddAgentStatus expected)
    {
        var handler = new Handler(code, """{"status":"awaiting_tool_grant","templateId":"ada","version":1}""");
        var outcome = await Client(handler).AddAgentAsync(new AddAgentInput("Ada", "p", null, [], []), TestContext.Current.CancellationToken);
        Assert.Equal(expected, outcome.Status);
    }

    [Fact]
    public async Task A_transport_failure_is_unavailable_not_an_exception()
    {
        var outcome = await Client(new Handler(HttpStatusCode.OK, "") { Throw = true }).AddAgentAsync(new AddAgentInput("Ada", "p", null, [], []), TestContext.Current.CancellationToken);
        Assert.Equal(AddAgentStatus.Unavailable, outcome.Status);
    }

    [Fact]
    public async Task A_direct_chat_posts_kind_dm_and_reads_the_added_agents()
    {
        var id = Guid.NewGuid();
        var gc = Guid.NewGuid();
        var handler = new Handler(HttpStatusCode.Created, $$"""{"gcId":"{{gc}}","added":["{{id}}"]}""");
        var outcome = await Client(handler).OpenChatAsync(new OpenChatInput("", true, [id.ToString()]), TestContext.Current.CancellationToken);

        Assert.Equal(OpenChatStatus.Opened, outcome.Status);
        Assert.Equal(gc.ToString("D"), outcome.GcId);
        Assert.Equal([id.ToString("D")], outcome.Added);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("dm", body.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task An_agent_id_that_is_not_a_guid_is_refused_before_anything_is_sent()
    {
        var handler = new Handler(HttpStatusCode.Created, "{}");
        var outcome = await Client(handler).OpenChatAsync(new OpenChatInput("x", false, ["nope"]), TestContext.Current.CancellationToken);
        Assert.Equal(OpenChatStatus.Invalid, outcome.Status);
        Assert.Null(handler.Path);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, OpenChatStatus.AgentNotFound)]
    [InlineData(HttpStatusCode.Forbidden, OpenChatStatus.NotOwner)]
    [InlineData(HttpStatusCode.BadRequest, OpenChatStatus.Invalid)]
    public async Task Each_chat_status_maps_to_one_outcome(HttpStatusCode code, OpenChatStatus expected)
    {
        var outcome = await Client(new Handler(code, "{}")).OpenChatAsync(new OpenChatInput("x", false, []), TestContext.Current.CancellationToken);
        Assert.Equal(expected, outcome.Status);
    }

    private sealed class Handler(HttpStatusCode code, string json) : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public string? Body { get; private set; }
        public string? Authorization { get; private set; }
        public bool Throw { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Throw)
            {
                throw new HttpRequestException("offline");
            }

            Path = request.RequestUri!.AbsolutePath;
            Authorization = request.Headers.Authorization?.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}

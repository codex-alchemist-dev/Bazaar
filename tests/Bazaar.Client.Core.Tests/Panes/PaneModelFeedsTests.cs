using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.PaneFeeds;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.Core.Tests.Panes;

[Collection("ClientCredential")]
public sealed class PaneModelFeedsTests : IDisposable
{
    private static readonly JsonElement _empty = JsonElement.Parse("{}");

    public PaneModelFeedsTests() => ClientCredential.Clear();

    public void Dispose() => ClientCredential.Clear();

    private sealed class FakeServer : HttpMessageHandler
    {
        public List<(string Method, string Path, string? Bearer)> Requests { get; } = [];

        public Func<string, HttpResponseMessage> Answer { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method.Method, request.RequestUri!.AbsolutePath.TrimStart('/'), request.Headers.Authorization?.ToString()));
            return Task.FromResult(Answer(request.RequestUri.AbsolutePath.TrimStart('/')));
        }

        public static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static PaneModelFeeds FeedsOver(FakeServer server)
    {
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:8080/"));
        var http = new HttpClient(server) { BaseAddress = endpoint.BaseAddress };
        return new PaneModelFeeds().Add(new HttpPaneModelFeed(PaneKinds.Org, http, () => endpoint.Credential, HttpMethod.Post, "company/org", "{}"));
    }

    [Fact]
    public async Task A_signed_in_head_sends_its_bearer_token_and_opens_the_pane_with_the_servers_model()
    {
        ClientCredential.Use(() => "access-token");
        var server = new FakeServer { Answer = _ => FakeServer.Json("""{"projects":[],"agents":[{"id":"a1","name":"Ada"}],"edges":[]}""") };

        var descriptor = await FeedsOver(server).ResolveAsync(PaneKinds.Org, "Org", _empty, TestContext.Current.CancellationToken);

        Assert.Equal("Bearer access-token", Assert.Single(server.Requests).Bearer);
        Assert.Equal("Ada", descriptor.Model.GetProperty("agents")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_kind_with_no_feed_opens_with_the_given_fallback()
    {
        var descriptor = await FeedsOver(new FakeServer()).ResolveAsync(PaneKinds.Kanban, "Board", JsonElement.Parse("""{"cards":[]}"""), TestContext.Current.CancellationToken);
        Assert.Equal(0, descriptor.Model.GetProperty("cards").GetArrayLength());
    }

    [Fact]
    public async Task A_failing_server_is_reported_and_the_pane_opens_with_the_fallback()
    {
        var server = new FakeServer { Answer = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized) };
        var reports = new List<string>();

        var descriptor = await FeedsOver(server).ResolveOrFallbackAsync(PaneKinds.Org, "Org", _empty, reports.Add, TestContext.Current.CancellationToken);

        Assert.Single(reports);
        Assert.Equal(JsonValueKind.Object, descriptor.Model.ValueKind);
    }

    [Fact]
    public async Task Every_server_described_pane_has_a_feed_over_its_route_and_the_analytics_model_is_unwrapped()
    {
        ClientCredential.Use(() => "t");
        var server = new FakeServer
        {
            Answer = path => FakeServer.Json(path == "analytics" ? """{"kind":"bazaar.agent-analytics","model":{"agents":[]}}""" : """{"ok":true}"""),
        };
        var endpoint = new ServerEndpoint(new Uri("http://127.0.0.1:8080/"));
        var feeds = ServerPaneFeeds.Create(endpoint, "linux");
        foreach (var kind in new[] { PaneKinds.Org, PaneKinds.Calendar, PaneKinds.InterruptStack, PaneKinds.AgentAnalytics, PaneKinds.Dashboard })
        {
            Assert.True(feeds.Has(kind), kind);
        }

        // The feeds built over a real endpoint would hit the network; rebuild one over the fake to read the unwrapped analytics model.
        var http = new HttpClient(server) { BaseAddress = endpoint.BaseAddress };
        var analytics = new HttpPaneModelFeed(PaneKinds.AgentAnalytics, http, () => endpoint.Credential, HttpMethod.Get, "analytics", modelMember: "model");
        var model = await analytics.LoadModelAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, model.GetProperty("agents").GetArrayLength());
        Assert.Equal("Bearer t", server.Requests[0].Bearer);
    }
}

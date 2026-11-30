using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Constellation.Http;
using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Constellation.Http.Tests;

/// <summary>The graph read route over a recording handler: the guard, the viewer it passes on and the JSON the pane reads.</summary>
public sealed class ConstellationGraphRouteTests : IAsyncLifetime
{
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingHandler : IConstellationGraphReadHandler
    {
        public GraphViewer? Last { get; private set; }

        public Task<ConstellationGraphRead> ReadAsync(GraphViewer viewer, CancellationToken cancellationToken = default)
        {
            Last = viewer;
            return Task.FromResult(new ConstellationGraphRead(
                12, false, 2, [new GraphNode("a", GraphNodeKind.Unspecified), new GraphNode("b")], [new GraphEdge("a", "b")]));
        }
    }

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private RecordingHandler _handler = null!;

    public async ValueTask InitializeAsync()
    {
        _handler = new RecordingHandler();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<IConstellationGraphReadHandler>(_handler);
        _app = builder.Build();
        _app.MapBazaarConstellationRoutes(GuardAsync);
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        http.Request.Headers.Authorization.ToString() is "Bearer alice" or "Bearer bob"
            ? run(http, new PrincipalRef(_alice, http.Request.Headers.Authorization.ToString() == "Bearer alice" ? "owner" : "human"))
            : Task.FromResult<IResult>(Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized));

    private async Task<HttpResponseMessage> PostGraphAsync(string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/constellation/graph") { Content = new StringContent("{}") };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_request_without_a_token_is_refused_before_the_handler()
    {
        using var response = await PostGraphAsync(null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(_handler.Last);
    }

    [Fact]
    public async Task The_owner_reads_the_graph_in_the_shape_the_pane_model_expects()
    {
        using var response = await PostGraphAsync("alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = json.RootElement;
        Assert.Equal(12, root.GetProperty("graphVersion").GetInt64());
        Assert.False(root.GetProperty("clustersOnly").GetBoolean());
        Assert.Equal(["a", "b"], root.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetString()));
        Assert.Equal("a", root.GetProperty("edges")[0].GetProperty("from").GetString());
        Assert.True(_handler.Last!.IsOwner);
    }

    [Fact]
    public async Task A_member_who_is_not_the_owner_is_read_as_a_viewer_without_owner_rights()
    {
        using var response = await PostGraphAsync("bob");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(_handler.Last!.IsOwner);
    }
}

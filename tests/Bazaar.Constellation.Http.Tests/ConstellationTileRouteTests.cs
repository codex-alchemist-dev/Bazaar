using System.Net;
using System.Net.Http.Headers;
using System.Text;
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

/// <summary>The tile route over a recording handler: the guard, the body checks and the status and body the handler returns.</summary>
public sealed class ConstellationTileRouteTests : IAsyncLifetime
{
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private const string _validBody = """{"view_id":"v1","graph_version":7,"tier":"Far","min_x":-1,"min_y":-1,"min_z":-1,"max_x":1,"max_y":1,"max_z":1,"max_nodes":10}""";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class RecordingTiles : IConstellationTileHandler
    {
        public int Calls { get; private set; }

        public ViewportRequest? Last { get; private set; }

        public TileResponse Response { get; set; } = new(StatusCodes.Status200OK, "application/x-bazaar-tile", [1, 2, 3]);

        public Task<TileResponse> HandleAsync(ViewportRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = request;
            return Task.FromResult(Response);
        }
    }

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private RecordingTiles _tiles = null!;

    public async ValueTask InitializeAsync()
    {
        _tiles = new RecordingTiles();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<IConstellationTileHandler>(_tiles);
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

    // Stands in for HttpSurfaceEndpoints.Guarded: "alice" runs the route as the owner, "bob" as a plain member, anything else answers 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run) =>
        http.Request.Headers.Authorization.ToString() is "Bearer alice" or "Bearer bob"
            ? run(http, new PrincipalRef(_alice, http.Request.Headers.Authorization.ToString() == "Bearer alice" ? "owner" : "human"))
            : Task.FromResult<IResult>(Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized));

    private async Task<HttpResponseMessage> PostTilesAsync(string body, string? token = "alice")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/constellation/tiles")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_request_without_a_token_is_refused_by_the_guard_and_never_reaches_the_handler()
    {
        using var response = await PostTilesAsync(_validBody, token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, _tiles.Calls);
    }

    [Fact]
    public async Task A_valid_request_returns_the_handler_frame_and_passes_the_viewport_on()
    {
        using var response = await PostTilesAsync(_validBody);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-bazaar-tile", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 1, 2, 3 }, await response.Content.ReadAsByteArrayAsync(Ct));

        Assert.NotNull(_tiles.Last);
        Assert.Equal("v1", _tiles.Last.ViewId);
        Assert.Equal(7L, _tiles.Last.GraphVersion);
        Assert.Equal(ZoomTier.Far, _tiles.Last.Tier);
        Assert.Equal(10, _tiles.Last.MaxNodes);
    }

    [Fact]
    public async Task A_member_who_is_not_the_owner_gets_no_tile_from_a_handler_that_knows_nothing_about_viewers()
    {
        using var response = await PostTilesAsync(_validBody, token: "bob");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _tiles.Calls);
    }

    [Fact]
    public async Task The_handler_status_and_body_are_sent_as_they_are()
    {
        _tiles.Response = new TileResponse(StatusCodes.Status404NotFound, "application/json", "{\"error\":\"gone\"}"u8.ToArray());

        using var response = await PostTilesAsync(_validBody);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("{\"error\":\"gone\"}", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_body_that_is_not_json_is_a_bad_request()
    {
        using var response = await PostTilesAsync("{not json");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"bad_request\"", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, _tiles.Calls);
    }

    [Fact]
    public async Task An_empty_body_is_a_bad_request()
    {
        using var response = await PostTilesAsync(string.Empty);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _tiles.Calls);
    }

    [Fact]
    public async Task An_inverted_box_is_a_bad_request()
    {
        var inverted = _validBody.Replace("\"min_x\":-1", "\"min_x\":5", StringComparison.Ordinal);

        using var response = await PostTilesAsync(inverted);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _tiles.Calls);
    }

    [Fact]
    public async Task An_unknown_zoom_tier_is_a_bad_request()
    {
        var sideways = _validBody.Replace("\"tier\":\"Far\"", "\"tier\":\"Sideways\"", StringComparison.Ordinal);

        using var response = await PostTilesAsync(sideways);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _tiles.Calls);
    }

    [Fact]
    public async Task A_body_over_the_limit_is_refused_before_it_is_read()
    {
        var padded = _validBody + new string(' ', 4096);

        using var response = await PostTilesAsync(padded);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("\"too_large\"", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, _tiles.Calls);
    }
}

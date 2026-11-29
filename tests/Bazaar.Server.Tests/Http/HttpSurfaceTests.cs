using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Constellation;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Http;
using Bazaar.Server.Providers;
using Bazaar.Server.Tests.Wire.Harness;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Http;

public sealed class HttpSurfaceTests : IAsyncLifetime
{
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
    private static readonly Guid _readableGc = Guid.Parse("00000000-0000-7000-8000-00000000c001");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class GrantTable : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) => ValueTask.FromResult(
            gcId == _readableGc && viewer.Id == _alice ? GcReadGrant.Through(5) : GcReadGrant.Denied);
    }

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddBazaarWire(builder.Configuration);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuthenticator()
            .Allow("alice", new PrincipalRef(_alice, "human")).Allow("bob", new PrincipalRef(_bob, "human")));
        builder.Services.AddSingleton<IGcReadAccess, GrantTable>();
        builder.Services.AddBazaarHttpSurface(builder.Configuration);
        new ConstellationComponent().AddServices(builder.Services, builder.Configuration);
        var app = builder.Build();
        app.MapBazaarHttpSurface();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private const string _tileBody = """{"view_id":"v1","graph_version":0,"tier":"Far","min_x":-1,"min_y":-1,"min_z":-1,"max_x":1,"max_y":1,"max_z":1,"max_nodes":10}""";

    [Fact]
    public async Task Tile_endpoint_requires_a_token()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Req(HttpMethod.Post, "/constellation/tiles", null, Encoding.UTF8.GetBytes(_tileBody)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Tile_endpoint_returns_a_binary_frame_for_an_empty_graph()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Req(HttpMethod.Post, "/constellation/tiles", "alice", Encoding.UTF8.GetBytes(_tileBody)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/x-bazaar-tile", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task Tile_endpoint_rejects_a_bad_body_and_an_inverted_box()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var bad = await client.SendAsync(Req(HttpMethod.Post, "/constellation/tiles", "alice", Encoding.UTF8.GetBytes("{not json")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

            var inverted = _tileBody.Replace("\"min_x\":-1", "\"min_x\":5", StringComparison.Ordinal);
            var response = await client.SendAsync(Req(HttpMethod.Post, "/constellation/tiles", "alice", Encoding.UTF8.GetBytes(inverted)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    private static HttpRequestMessage Req(HttpMethod method, string url, string? token = "alice", byte[]? body = null, params (string, string)[] headers)
    {
        var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        foreach (var (k, v) in headers) request.Headers.TryAddWithoutValidation(k, v);
        if (body is not null) request.Content = new ByteArrayContent(body);
        return request;
    }

    [Fact]
    public void Limiter_refills_with_time_and_does_not_share_state_with_other_instances()
    {
        var clock = new Cdax.Testing.FakeClock();
        var options = new HttpSurfaceOptions { RequestBurst = 2, RequestsPerSecond = 1 };
        var a = new HttpRateLimiter(options, clock);
        var b = new HttpRateLimiter(options, clock);
        Assert.True(a.TryAcquire(_alice, out _));
        Assert.True(a.TryAcquire(_alice, out _));
        Assert.False(a.TryAcquire(_alice, out var wait));
        Assert.True(wait >= 1);
        Assert.True(b.TryAcquire(_alice, out _));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(a.TryAcquire(_alice, out _));
    }

}

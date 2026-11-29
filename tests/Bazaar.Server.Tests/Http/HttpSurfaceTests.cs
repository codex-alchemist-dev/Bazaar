using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Search;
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
    private static readonly Guid _secretGc = Guid.Parse("00000000-0000-7000-8000-00000000c002");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class FixedSearch : ISearchService
    {
        public bool Available => true;

        public Task IndexAsync(SearchDocument doc, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<SearchHit>> QueryAsync(SearchQuery query, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SearchHit>>([new("1", 0.9), new("5", 0.5), new("9", 0.1)]);
    }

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
        builder.Services.AddSingleton<ISearchService, FixedSearch>();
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

    [Theory]
    [InlineData("GET", "/search?gc=00000000-0000-7000-8000-00000000c001&q=x")]
    [InlineData("GET", "/vault/search?vault=00000000-0000-7000-8000-00000000d001&q=x")]
    [InlineData("GET", "/vault/doc?vault=00000000-0000-7000-8000-00000000d001&doc=00000000-0000-7000-8000-00000000e001&ordinal=0")]
    public async Task Unauthenticated_requests_are_rejected(string method, string url)
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var none = await client.SendAsync(Req(new HttpMethod(method), url, null), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
            var bad = await client.SendAsync(Req(new HttpMethod(method), url, "wrong"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_search_rejects_bad_parameters_before_searching()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var noVault = await client.SendAsync(Req(HttpMethod.Get, "/vault/search?q=auth"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, noVault.StatusCode);
            var emptyQuery = await client.SendAsync(Req(HttpMethod.Get, "/vault/search?vault=00000000-0000-7000-8000-00000000d001&q="), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, emptyQuery.StatusCode);
            var longQuery = await client.SendAsync(Req(HttpMethod.Get, "/vault/search?vault=00000000-0000-7000-8000-00000000d001&q=" + new string('x', 201)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, longQuery.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_doc_rejects_missing_or_negative_parameters()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var missing = await client.SendAsync(Req(HttpMethod.Get, "/vault/doc?vault=00000000-0000-7000-8000-00000000d001&doc=00000000-0000-7000-8000-00000000e001"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            var notAGuid = await client.SendAsync(Req(HttpMethod.Get, "/vault/doc?vault=nope&doc=00000000-0000-7000-8000-00000000e001&ordinal=0"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, notAGuid.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_doc_is_unavailable_when_the_search_component_is_not_registered()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Req(HttpMethod.Get, "/vault/doc?vault=00000000-0000-7000-8000-00000000d001&doc=00000000-0000-7000-8000-00000000e001&ordinal=0"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_search_is_unavailable_when_the_search_component_is_not_registered()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var response = await client.SendAsync(Req(HttpMethod.Get, "/vault/search?vault=00000000-0000-7000-8000-00000000d001&q=auth"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task Search_returns_only_readable_gcs_and_seqs()
    {
        var (app, client) = await StartAsync();
        await using (app)
        {
            var ok = await client.SendAsync(Req(HttpMethod.Get, $"/search?gc={_readableGc}&q=hello"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            // Seq 9 is past the viewer's left_seq (5).
            Assert.Equal([1L, 5L], doc.RootElement.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("seq").GetInt64()).ToArray());

            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Get, $"/search?gc={_secretGc}&q=hello"), TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Get, $"/search?gc={_readableGc}&q=hello", "bob"), TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Req(HttpMethod.Get, $"/search?gc={_readableGc}"), TestContext.Current.CancellationToken)).StatusCode);
        }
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

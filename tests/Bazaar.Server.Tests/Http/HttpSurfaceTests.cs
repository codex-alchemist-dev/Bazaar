using Bazaar.Http.RateLimiting;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Bazaar.Constellation.Http;
using Bazaar.Contracts.Gc;
using Bazaar.Contracts.Graph;
using Bazaar.Server.Constellation;
using Bazaar.Server.Constellation.Tiles;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Http.Auth;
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
    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-0000000000f0");
    private static readonly Guid _agent = Guid.Parse("00000000-0000-7000-8000-0000000000a9");
    private static readonly Guid _readableGc = Guid.Parse("00000000-0000-7000-8000-00000000c001");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class GrantTable : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) => ValueTask.FromResult(
            gcId == _readableGc && viewer.Id == _alice ? GcReadGrant.Through(5) : GcReadGrant.Denied);
    }

    /// <summary>A graph that differs by viewer scope, like the Vault graph does. It knows no viewer beyond the owner and one agent.</summary>
    private sealed class ViewerGraphs : IConstellationGraphSource
    {
        public Task<GraphSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Chain(5, 6));

        public Task<GraphSnapshot> GetSnapshotAsync(GraphViewer viewer, CancellationToken cancellationToken = default) =>
            Task.FromResult(viewer.IsOwner ? Chain(5, 6)
                : viewer.AgentOwner == "agent:a" ? Chain(7, 2)
                : new GraphSnapshot(0, [], []));
    }

    private sealed class AgentViewers : IGraphViewerFactory
    {
        public GraphViewer ForAgent(Guid agentId) => new(IsOwner: false, AgentOwner: "agent:a");
    }

    private static GraphSnapshot Chain(long version, int count) =>
        new(version,
            Enumerable.Range(0, count).Select(i => new GraphNode($"n{i}")).ToArray(),
            Enumerable.Range(0, count - 1).Select(i => new GraphEdge($"n{i}", $"n{i + 1}")).ToArray());

    private static async Task<(WebApplication App, HttpClient Client)> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddBazaarWire(builder.Configuration);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuthenticator()
            .Allow("alice", new PrincipalRef(_alice, "human")).Allow("bob", new PrincipalRef(_bob, "human"))
            .Allow("owner", new PrincipalRef(_owner, "owner")).Allow("agent", new PrincipalRef(_agent, "agent")));
        builder.Services.AddSingleton<IGcReadAccess, GrantTable>();
        builder.Services.AddBazaarHttpRateLimiting(builder.Configuration);
        builder.Services.AddSingleton<Bazaar.Server.Http.Auth.IHttpCallerAuthenticator, Bazaar.Server.Http.Auth.HttpCallerAuthenticator>();
        builder.Services.AddSingleton<IConstellationGraphSource, ViewerGraphs>();
        builder.Services.AddSingleton<IGraphViewerFactory>(new AgentViewers());
        new ConstellationComponent().AddServices(builder.Services, builder.Configuration);
        var app = builder.Build();
        app.MapBazaarConstellationRoutes(HttpCallerGuard.Guarded);
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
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
        var options = new HttpRateLimitOptions { RequestBurst = 2, RequestsPerSecond = 1 };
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

    private static async Task<(int Status, string[] Ids)> TileAsync(HttpClient client, string token, long graphVersion)
    {
        var body = $$"""{"view_id":"v","graph_version":{{graphVersion}},"tier":"Far","min_x":-1000000,"min_y":-1000000,"min_z":-1000000,"max_x":1000000,"max_y":1000000,"max_z":1000000,"max_nodes":100}""";
        using var request = Req(HttpMethod.Post, "/constellation/tiles", token, Encoding.UTF8.GetBytes(body));
        request.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        if (!response.IsSuccessStatusCode) return ((int)response.StatusCode, []);
        var frame = TileFrameBinaryCodec.Decode(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        return ((int)response.StatusCode, frame.NodeIds.ToArray());
    }

    [Fact]
    public async Task Tile_endpoint_serves_each_principal_only_its_own_projection()
    {
        var (app, client) = await StartAsync();
        using var _ = client;
        await using var __ = app;

        var owner = await TileAsync(client, "owner", 5);
        var agent = await TileAsync(client, "agent", 7);
        var human = await TileAsync(client, "alice", 0);

        Assert.Equal(6, owner.Ids.Length);
        Assert.Equal(["n0", "n1"], agent.Ids);
        // A signed-in member who is neither the owner nor an agent reads nothing: an empty tile, never the owner's graph.
        Assert.Equal(200, human.Status);
        Assert.Empty(human.Ids);
        // Another principal's graph version is a stale view, not a way to read that graph.
        Assert.Equal(409, (await TileAsync(client, "agent", 5)).Status);
        Assert.Equal(409, (await TileAsync(client, "alice", 5)).Status);
    }
}

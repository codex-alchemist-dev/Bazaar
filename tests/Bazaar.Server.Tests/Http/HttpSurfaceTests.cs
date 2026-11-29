using Bazaar.Http.RateLimiting;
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
        builder.Services.AddBazaarHttpRateLimiting(builder.Configuration);
        new ConstellationComponent().AddServices(builder.Services, builder.Configuration);
        var app = builder.Build();
        app.MapBazaarHttpSurface();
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

}

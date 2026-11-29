using System.Net;
using Bazaar.Server.RateLimits;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.WebAdmin.Tests.Http;

public sealed class RateLimitRouteTests
{
    private sealed class Limiter(bool allow) : IRateLimiter
    {
        public string? Policy { get; private set; }

        public RateLimitDecision TryAcquire(RateLimitPolicy policy, string scopeKey)
        {
            Policy = policy.Name;
            return allow ? new(true, 1, TimeSpan.Zero) : new(false, 0, TimeSpan.FromSeconds(30));
        }
    }

    [Fact]
    public async Task Denied_request_is_429_with_retry_after()
    {
        var limiter = new Limiter(false);
        await using var h = await AdminTestHost.StartAsync(configure: s => s.AddSingleton<IRateLimiter>(limiter));
        var r = await h.Client.GetAsync(new Uri(h.BaseUri, "/admin/api/status"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode);
        Assert.Equal("30", Assert.Single(r.Headers.GetValues("Retry-After")));
        Assert.Equal("admin", limiter.Policy);
    }

    [Fact]
    public async Task Allowed_request_reaches_the_gate()
    {
        await using var h = await AdminTestHost.StartAsync(configure: s => s.AddSingleton<IRateLimiter>(new Limiter(true)));
        var r = await h.Client.GetAsync(new Uri(h.BaseUri, "/admin/api/status"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }
}

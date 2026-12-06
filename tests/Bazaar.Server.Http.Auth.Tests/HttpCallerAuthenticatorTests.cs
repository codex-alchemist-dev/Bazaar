using System.Net;
using System.Net.Http.Headers;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Http.Auth.Tests;

public sealed class HttpCallerAuthenticatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly PrincipalRef _owner = new(Guid.Parse("00000000-0000-7000-8000-0000000000f0"), "owner");
    private static readonly PrincipalRef _human = new(Guid.Parse("00000000-0000-7000-8000-0000000000a1"), "human");

    private sealed class Tokens : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value switch
            {
                "owner" => AuthResult.Success(_owner),
                "human" => AuthResult.Success(_human),
                "bound" => AuthResult.Success(_human, deviceId: "dev-1"),
                "expired" => AuthResult.Success(_human, expiresAt: _now.AddSeconds(-1)),
                "fresh" => AuthResult.Success(_human, expiresAt: _now.AddMinutes(5)),
                _ => AuthResult.Fail("unknown"),
            });
    }

    private sealed class Limiter(int allowed) : IHttpRateLimiter
    {
        private int _left = allowed;

        public bool TryAcquire(Guid principal, out int retryAfterSeconds)
        {
            retryAfterSeconds = 7;
            return _left-- > 0;
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static ServiceProvider Services(int allowed = 100, bool authenticator = true, bool wire = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new FixedClock());
        services.AddSingleton<IHttpRateLimiter>(new Limiter(allowed));
        if (wire) services.AddSingleton<IConnectionAuthenticator, Tokens>();
        services.AddSingleton(Options.Create(new WireOptions()));
        if (authenticator) services.AddSingleton<IHttpCallerAuthenticator, HttpCallerAuthenticator>();
        return services.BuildServiceProvider();
    }

    private static DefaultHttpContext Request(ServiceProvider services, string? token, bool https = true, IPAddress? remote = null)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.IsHttps = https;
        http.Connection.RemoteIpAddress = remote ?? IPAddress.Loopback;
        if (token is not null) http.Request.Headers.Authorization = "Bearer " + token;
        return http;
    }

    private static int Status(IResult? result, HttpContext http)
    {
        Assert.NotNull(result);
        http.Response.Body = new MemoryStream();
        result.ExecuteAsync(http).GetAwaiter().GetResult();
        return http.Response.StatusCode;
    }

    [Fact]
    public async Task No_credential_is_unauthorized_with_a_bearer_challenge()
    {
        using var services = Services();
        var http = Request(services, token: null);

        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);

        Assert.Null(principal);
        Assert.Equal(StatusCodes.Status401Unauthorized, Status(failure, http));
        Assert.Equal("Bearer", http.Response.Headers.WWWAuthenticate.ToString());
    }

    [Fact]
    public async Task An_unknown_token_is_unauthorized()
    {
        using var services = Services();
        var http = Request(services, "nope");

        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);

        Assert.Null(principal);
        Assert.Equal(StatusCodes.Status401Unauthorized, Status(failure, http));
    }

    [Fact]
    public async Task An_expired_bearer_is_unauthorized_and_a_fresh_one_passes()
    {
        using var services = Services();
        var expired = Request(services, "expired");
        var fresh = Request(services, "fresh");

        var (expiredPrincipal, expiredFailure) = await HttpCallerGuard.AuthenticateAsync(expired);
        var (freshPrincipal, freshFailure) = await HttpCallerGuard.AuthenticateAsync(fresh);

        Assert.Null(expiredPrincipal);
        Assert.Equal(StatusCodes.Status401Unauthorized, Status(expiredFailure, expired));
        Assert.Equal(_human, freshPrincipal);
        Assert.Null(freshFailure);
    }

    [Fact]
    public async Task The_device_the_credential_is_bound_to_is_left_on_the_request_and_an_unbound_one_leaves_none()
    {
        using var services = Services();
        var bound = Request(services, "bound");
        var unbound = Request(services, "human");
        unbound.Items[HttpCallerItems.DeviceIdKey] = "stale";

        await HttpCallerGuard.AuthenticateAsync(bound);
        await HttpCallerGuard.AuthenticateAsync(unbound);

        Assert.Equal("dev-1", HttpCallerItems.BoundDeviceId(bound));
        Assert.Null(HttpCallerItems.BoundDeviceId(unbound));
    }

    [Fact]
    public async Task The_owner_is_handed_to_the_route_as_kind_owner()
    {
        using var services = Services();
        var http = Request(services, "owner");

        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);

        Assert.Null(failure);
        Assert.Equal("owner", principal!.Kind);
        Assert.Equal(_owner.Id, principal.Id);
    }

    [Fact]
    public async Task Over_the_rate_bucket_is_429_with_retry_after_and_the_route_does_not_run()
    {
        using var services = Services(allowed: 1);
        var ran = 0;
        Task<IResult> Run(HttpContext c, PrincipalRef p)
        {
            ran++;
            return Task.FromResult(Results.Ok());
        }

        var first = Request(services, "human");
        var second = Request(services, "human");
        await HttpCallerGuard.Guarded(first, Run);
        var refused = await HttpCallerGuard.Guarded(second, Run);

        Assert.Equal(1, ran);
        Assert.Equal(StatusCodes.Status429TooManyRequests, Status(refused, second));
        Assert.Equal("7", second.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Plaintext_off_the_machine_is_forbidden_before_the_token_is_read()
    {
        using var services = Services();
        var http = Request(services, "owner", https: false, remote: IPAddress.Parse("203.0.113.9"));

        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);

        Assert.Null(principal);
        Assert.Equal(StatusCodes.Status403Forbidden, Status(failure, http));
    }

    [Fact]
    public async Task Without_an_authenticator_or_a_wire_authenticator_every_guard_refuses_with_503()
    {
        using var noPort = Services(authenticator: false);
        using var noWire = Services(wire: false);

        var a = Request(noPort, "owner");
        var b = Request(noWire, "owner");

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Status(await HttpCallerGuard.GuardAsync(a), a));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Status(await HttpCallerGuard.GuardAsync(b), b));
    }

    [Fact]
    public async Task GuardAsync_is_null_for_a_valid_caller()
    {
        using var services = Services();

        Assert.Null(await HttpCallerGuard.GuardAsync(Request(services, "human")));
    }

    [Fact]
    public async Task RequireBazaarAuth_filters_unauthenticated_callers_and_runs_the_route_for_valid_ones()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        builder.Services.AddSingleton<IHttpRateLimiter>(new Limiter(100));
        builder.Services.AddSingleton<IConnectionAuthenticator, Tokens>();
        builder.Services.AddSingleton(Options.Create(new WireOptions()));
        builder.Services.AddSingleton<IHttpCallerAuthenticator, HttpCallerAuthenticator>();
        var app = builder.Build();
        app.MapGet("/guarded", () => Results.Ok(new { ok = true })).RequireBazaarAuth();
        await app.StartAsync(Ct);
        await using (app)
        {
            var client = app.GetTestClient();
            var anonymous = await client.GetAsync("/guarded", Ct);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "human");
            var signedIn = await client.GetAsync("/guarded", Ct);

            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        }
    }
}

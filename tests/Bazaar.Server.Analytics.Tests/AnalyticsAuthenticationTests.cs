using System.Net;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Analytics.Tests;

/// <summary>The <c>/analytics</c> guard: TLS rule, bearer, rate bucket, and the viewer the principal kind gives.</summary>
public class AnalyticsAuthenticationTests
{
    private sealed class Authenticator(AuthResult result) : IConnectionAuthenticator
    {
        public string? LastToken { get; private set; }

        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken)
        {
            LastToken = credential?.Value;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Limiter(bool allow) : IHttpRateLimiter
    {
        public bool TryAcquire(Guid principal, out int retryAfterSeconds)
        {
            retryAfterSeconds = allow ? 0 : 7;
            return allow;
        }
    }

    private static ServiceProvider Services(AuthResult auth, bool allow = true, bool allowPlaintext = false)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<WireOptions>>(Options.Create(new WireOptions { AllowPlaintextOverlay = allowPlaintext }));
        services.AddSingleton<IConnectionAuthenticator>(new Authenticator(auth));
        services.AddSingleton<IHttpRateLimiter>(new Limiter(allow));
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        return services.BuildServiceProvider();
    }

    private static DefaultHttpContext Request(ServiceProvider services, string? bearer, string remote = "127.0.0.1", bool https = true)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        http.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        http.Request.IsHttps = https;
        if (bearer is not null)
        {
            http.Request.Headers.Authorization = "Bearer " + bearer;
        }

        return http;
    }

    private static async Task<(AnalyticsResolution Resolution, int? Status)> Run(DefaultHttpContext http)
    {
        var resolution = await AnalyticsAuthentication.ResolveAsync(http);
        if (resolution.Failure is not { } failure)
        {
            return (resolution, null);
        }

        await failure.ExecuteAsync(http);
        return (resolution, http.Response.StatusCode);
    }

    [Fact]
    public async Task Plaintext_from_a_remote_address_is_forbidden_before_any_credential_is_read()
    {
        var services = Services(new AuthResult(true, new PrincipalRef(Guid.NewGuid(), "owner"), "d", null, null));
        var (_, status) = await Run(Request(services, "token", remote: "10.0.0.5", https: false));
        Assert.Equal(StatusCodes.Status403Forbidden, status);
    }

    [Fact]
    public async Task Missing_bearer_is_unauthorized()
    {
        var services = Services(new AuthResult(true, new PrincipalRef(Guid.NewGuid(), "owner"), "d", null, null));
        var (_, status) = await Run(Request(services, bearer: null));
        Assert.Equal(StatusCodes.Status401Unauthorized, status);
    }

    [Fact]
    public async Task Rejected_or_expired_credential_is_unauthorized()
    {
        var rejected = Services(new AuthResult(false, null, null, null, "bad"));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Run(Request(rejected, "t"))).Status);

        var expired = Services(new AuthResult(true, new PrincipalRef(Guid.NewGuid(), "owner"), "d", DateTimeOffset.UnixEpoch, null));
        Assert.Equal(StatusCodes.Status401Unauthorized, (await Run(Request(expired, "t"))).Status);
    }

    [Fact]
    public async Task Rate_limited_caller_gets_429_with_retry_after()
    {
        var services = Services(new AuthResult(true, new PrincipalRef(Guid.NewGuid(), "owner"), "d", null, null), allow: false);
        var http = Request(services, "t");
        var (_, status) = await Run(http);
        Assert.Equal(StatusCodes.Status429TooManyRequests, status);
        Assert.Equal("7", http.Response.Headers.RetryAfter.ToString());
    }

    [Theory]
    [InlineData("owner", true, false)]
    [InlineData("agent", false, true)]
    [InlineData("human", false, false)]
    public async Task Principal_kind_decides_the_viewer(string kind, bool owner, bool agent)
    {
        var id = Guid.NewGuid();
        var services = Services(new AuthResult(true, new PrincipalRef(id, kind), "d", null, null));
        var (resolution, status) = await Run(Request(services, "t"));
        Assert.Null(status);
        Assert.Equal(new AnalyticsViewer(id.ToString(), owner, agent), resolution.Viewer);
    }
}

using System.Globalization;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Http.Auth;

/// <summary>
/// The authentication step every route of the HTTP surface runs first (doc 02 WP10): transport check (403), bearer token (401), expiry
/// (401) and the HTTP rate limit (429). A missing wire authenticator or rate limiter is a refusal (503), never a pass. Errors never carry
/// paths or internal detail.
/// </summary>
public sealed class HttpCallerAuthenticator : IHttpCallerAuthenticator
{
    /// <inheritdoc />
    public async Task<(PrincipalRef? Principal, IResult? Failure)> AuthenticateAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var services = http.RequestServices;
        var wire = services.GetService<IOptions<WireOptions>>()?.Value;
        var connections = services.GetService<IConnectionAuthenticator>();
        var limiter = services.GetService<IHttpRateLimiter>();
        var time = services.GetService<TimeProvider>();
        if (wire is null || connections is null || limiter is null || time is null)
            return (null, Error(StatusCodes.Status503ServiceUnavailable, "unavailable"));

        // Credentials never travel in clear text off the machine unless the operator allowed an overlay network.
        var remote = http.Connection.RemoteIpAddress;
        if (!http.Request.IsHttps && !wire.AllowPlaintextOverlay && remote is not null && !System.Net.IPAddress.IsLoopback(remote))
            return (null, Error(StatusCodes.Status403Forbidden, "forbidden"));

        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        if (string.IsNullOrEmpty(token)) return (null, Unauthorized(http));

        var auth = await connections.AuthenticateAsync(new HelloCredential(token), new DeviceInfo("http", "http", string.Empty), http.RequestAborted);
        if (!auth.Ok || auth.Principal is null || (auth.ExpiresAt is { } expiry && expiry <= time.GetUtcNow()))
            return (null, Unauthorized(http));

        if (!limiter.TryAcquire(auth.Principal.Id, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
            return (null, Error(StatusCodes.Status429TooManyRequests, "rate_limited"));
        }

        // Routes that must bind a request to the connection's device (docs/design/74 section 5.6) read it from here.
        if (!string.IsNullOrEmpty(auth.DeviceId)) http.Items[HttpCallerItems.DeviceIdKey] = auth.DeviceId;
        else http.Items.Remove(HttpCallerItems.DeviceIdKey);
        return (auth.Principal, null);
    }

    private static IResult Unauthorized(HttpContext http)
    {
        http.Response.Headers.WWWAuthenticate = "Bearer";
        return Error(StatusCodes.Status401Unauthorized, "unauthorized");
    }

    private static IResult Error(int status, string code) => Results.Json(new { error = code }, statusCode: status);
}

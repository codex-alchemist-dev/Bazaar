using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.SignIn;

/// <summary>
/// The refresh route of doc 32 section 5: <c>POST /auth/refresh</c> exchanges a live refresh secret for a new access token and a
/// new refresh secret through <see cref="ITokenService"/>. The presented secret is retired by the service. A refused secret answers
/// one generic <c>invalid_grant</c>; the reason goes to the server log only. The route carries no credential, like the device routes.
/// </summary>
public static class AuthRefreshEndpoints
{
    private const string _logCategory = "Bazaar.Server.Http.AuthRefresh";

    /// <summary>Maps the refresh route. The token service is looked up per request, so the route answers 503 until one is registered.</summary>
    public static IEndpointRouteBuilder MapBazaarAuthRefreshRoutes(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost("/auth/refresh", HandleAsync).WithDisplayName("bazaar-auth-refresh");
        return routes;
    }

    // A RequestDelegate keeps the route trim and AOT safe (no delegate reflection).
    private static async Task HandleAsync(HttpContext http) => await (await RefreshAsync(http)).ExecuteAsync(http);

    private static async Task<IResult> RefreshAsync(HttpContext http)
    {
        var options = http.RequestServices.GetService<SignInOptions>() ?? SignInOptions.Default;
        if (TransportRefusal(http, options) is { } refusal) return refusal;
        var maxBytes = options.RefreshMaxBodyBytes;
        if (http.Request.ContentLength is { } declared && declared > maxBytes) return TooLarge();
        var (body, oversized) = await ReadAsync(http, AuthRefreshWireContext.Default.RefreshBody, maxBytes);
        if (oversized) return TooLarge();
        if (body is null
            || string.IsNullOrWhiteSpace(body.RefreshToken)
            || string.IsNullOrWhiteSpace(body.DeviceClass))
            return Error(StatusCodes.Status400BadRequest, "malformed_request");

        var tokens = http.RequestServices.GetService<ITokenService>();
        if (tokens is null) return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");

        // The device id is not part of this request; the token service matches the device by its class and the secret.
        var device = new DeviceInfo(string.Empty, body.DeviceClass, body.ClientBuild ?? string.Empty);
        try
        {
            var pair = await tokens.RefreshAsync(body.RefreshToken, device, http.RequestAborted);
            var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
            var expiresIn = Math.Max(0, (int)(pair.AccessTokenExpiresAt - now).TotalSeconds);
            return Results.Json(
                new TokenBodyResponse(pair.AccessToken, "Bearer", expiresIn, pair.RefreshToken),
                AuthRefreshWireContext.Default.TokenBodyResponse,
                contentType: "application/json",
                statusCode: StatusCodes.Status200OK);
        }
        catch (TokenRefreshException refused)
        {
            var logger = http.RequestServices.GetService<ILoggerFactory>()?.CreateLogger(_logCategory);
            if (logger is not null) AuthRefreshLog.RefreshRefused(logger, refused.Failure);
            return Error(StatusCodes.Status401Unauthorized, "invalid_grant");
        }
        catch (AccessTokenIssuerUnavailableException)
        {
            // No issuer is configured on this host. The secret was not rotated, so the client may retry once one is available.
            return Error(StatusCodes.Status503ServiceUnavailable, "unavailable");
        }
    }

    /// <summary>The same transport rule as the device routes: 403 for plaintext off the machine.</summary>
    private static IResult? TransportRefusal(HttpContext http, SignInOptions options)
    {
        var remote = http.Connection.RemoteIpAddress;
        var plaintextRemote = !http.Request.IsHttps && !options.AllowPlaintextOverlay && remote is not null && !System.Net.IPAddress.IsLoopback(remote);
        return plaintextRemote ? Error(StatusCodes.Status403Forbidden, "forbidden") : null;
    }

    private static IResult TooLarge() => Error(StatusCodes.Status413PayloadTooLarge, "payload_too_large");

    /// <summary>Reads at most <paramref name="maxBytes"/>; a longer body (also a chunked one) stops the read and reports oversized.</summary>
    private static async Task<(T? Value, bool Oversized)> ReadAsync<T>(HttpContext http, JsonTypeInfo<T> typeInfo, int maxBytes) where T : class
    {
        try
        {
            using var ms = new MemoryStream();
            var buffer = new byte[1024];
            int n;
            while ((n = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
            {
                if (ms.Length + n > maxBytes) return (null, true);
                ms.Write(buffer, 0, n);
            }

            ms.Position = 0;
            return (await JsonSerializer.DeserializeAsync(ms, typeInfo, http.RequestAborted), false);
        }
        catch (JsonException)
        {
            return (null, false);
        }
        catch (BadHttpRequestException)
        {
            return (null, false);
        }
    }

    private static IResult Error(int status, string code) =>
        Results.Json(new RefreshError(code), AuthRefreshWireContext.Default.RefreshError, contentType: "application/json", statusCode: status);
}

/// <summary>Request body for <c>POST /auth/refresh</c>.</summary>
public sealed record RefreshBody(
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("device_class")] string? DeviceClass,
    [property: JsonPropertyName("client_build")] string? ClientBuild);

/// <summary>The error body, <c>{"error": "..."}</c>.</summary>
public sealed record RefreshError([property: JsonPropertyName("error")] string Error);

/// <summary>The token pair the refresh route returns (doc 32 section 5).</summary>
public sealed record TokenBodyResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string RefreshToken);

/// <summary>Source-generated JSON for the refresh route (CLAUDE.md: System.Text.Json source generation).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.Unspecified)]
[JsonSerializable(typeof(RefreshBody))]
[JsonSerializable(typeof(TokenBodyResponse))]
[JsonSerializable(typeof(RefreshError))]
internal sealed partial class AuthRefreshWireContext : JsonSerializerContext;

/// <summary>Log lines for the refresh route. The reason is logged; the secret never is.</summary>
internal static partial class AuthRefreshLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Refresh credential refused: {Reason}.")]
    public static partial void RefreshRefused(ILogger logger, TokenRefreshFailure reason);
}

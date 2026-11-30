using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Http.Auth;

/// <summary>
/// Guards routes with the registered <see cref="IHttpCallerAuthenticator"/>. Host composition passes these members as the <c>guard</c> of a
/// module's route mapper, so the module never references an implementation. Every member fails closed: with no authenticator
/// registered the answer is 503 and the route does not run.
/// </summary>
public static class HttpCallerGuard
{
    /// <summary>Authenticates the request: the principal, or the refusal (401, 403, 429 or 503) to send as it is.</summary>
    public static async Task<(PrincipalRef? Principal, IResult? Failure)> AuthenticateAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var authenticator = http.RequestServices.GetService<IHttpCallerAuthenticator>();
        return authenticator is null
            ? (null, Error(StatusCodes.Status503ServiceUnavailable, "unavailable"))
            : await authenticator.AuthenticateAsync(http);
    }

    /// <summary>Guards one route: authentication first, then <paramref name="run"/> with the caller.</summary>
    public static async Task<IResult> Guarded(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var (principal, failure) = await AuthenticateAsync(http);
        return failure ?? await run(http, principal!);
    }

    /// <summary>Null when the caller may proceed, otherwise the refusal to send as it is.</summary>
    public static async ValueTask<IResult?> GuardAsync(HttpContext http)
    {
        var (_, failure) = await AuthenticateAsync(http);
        return failure;
    }

    /// <summary>An endpoint filter that authenticates first and only then runs the route.</summary>
    public static RouteHandlerBuilder RequireBazaarAuth(this RouteHandlerBuilder route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return route.AddEndpointFilter(async (context, next) =>
        {
            var failure = await GuardAsync(context.HttpContext);
            return failure ?? (await next(context) is IResult result ? result : Results.Empty);
        });
    }

    private static IResult Error(int status, string code) =>
        Results.Text("{\"error\":\"" + code + "\"}", "application/json; charset=utf-8", statusCode: status);
}

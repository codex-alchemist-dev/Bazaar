using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Kodo;

/// <summary>
/// The Kodo API's authorisation (doc 46 section 15): HTTP authentication first (supplied by the host, so this module never references the
/// host's guard), then the Kodo access check through <see cref="IKodoStreamAccess"/> (the owner by default). The authenticated principal,
/// never anything from the request, is what the control route hands to the Responder.
/// </summary>
public static class KodoAccessGuard
{
    /// <summary>The outcome of the host's HTTP authentication: the caller, or the refusal to send as it is.</summary>
    public readonly record struct Authentication(Guid? PrincipalId, string? Kind, IResult? Failure);

    /// <summary>
    /// Maps the Kodo API behind <paramref name="authenticate"/> and the Kodo access check. A missing access service, an unknown principal
    /// kind or a caller without view access is answered 403.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarKodoAuthorised(this IEndpointRouteBuilder app, Func<HttpContext, ValueTask<Authentication>> authenticate)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(authenticate);
        return app.MapBazaarKodo(route => route.AddEndpointFilter(async (context, next) =>
        {
            var auth = await authenticate(context.HttpContext);
            if (auth.Failure is not null)
            {
                return auth.Failure;
            }

            var access = context.HttpContext.RequestServices.GetService<IKodoStreamAccess>();
            if (access is null
                || auth.PrincipalId is not { } id
                || auth.Kind is not { } kindText
                || !Enum.TryParse(kindText, ignoreCase: true, out Bazaar.Contracts.Gc.PrincipalKind kind)
                || !await access.CanViewAsync(id, kind, context.HttpContext.RequestAborted))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            context.HttpContext.Items[KodoControlEndpoints.CallerItem] = new KodoCaller(id, kindText);
            return await next(context);
        }));
    }
}

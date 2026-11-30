using Bazaar.Server.Http;
using Microsoft.AspNetCore.Builder;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The route guard host composition hands to the neutral git routes (doc 52, Wire and routes). The git module takes a guard as a
/// route-builder function so it never references Bazaar.Server; the host supplies the same bearer and rate-bucket check every
/// guarded route uses, as an endpoint filter.
/// </summary>
public static class GitRouteGuard
{
    public static RouteHandlerBuilder Guard(RouteHandlerBuilder route) =>
        route.AddEndpointFilter(async (context, next) => (await HttpSurfaceEndpoints.GuardAsync(context.HttpContext)) ?? await next(context));
}

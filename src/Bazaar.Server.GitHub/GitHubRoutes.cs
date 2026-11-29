using Bazaar.Approvals;
using Bazaar.Server.GitHub.Webhooks;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.GitHub;

/// <summary>
/// The module's HTTP routes: the webhook ingress. The legacy <c>POST /github/merge</c> route is gone (doc 52, forges split); a
/// merge goes through the neutral owner-signed merge gate (<c>GitMergeRoutes</c>).
/// </summary>
public static class GitHubRoutes
{
    /// <summary>
    /// Maps the GitHub routes. The host calls this next to <c>MapBazaarHttpSurface</c> and passes its guard
    /// (<c>HttpSurfaceEndpoints.Guarded</c>), so this module does not reference the server project.
    /// </summary>
    public static IEndpointRouteBuilder MapBazaarGitHubRoutes(
        this IEndpointRouteBuilder routes,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guarded)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(guarded);
        routes.MapBazaarGitHubWebhook();
        return routes;
    }
}

using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.PsychWard.Http;

internal sealed class WardOwnerEndpoints : IModuleEndpoints
{
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarWardOwnerRoutes(route => route.RequireBazaarAuth());
    }
}

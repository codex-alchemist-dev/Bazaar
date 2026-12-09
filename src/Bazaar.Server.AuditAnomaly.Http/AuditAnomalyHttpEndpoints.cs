using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.AuditAnomaly.Http;

internal sealed class AuditAnomalyHttpEndpoints : IModuleEndpoints
{
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarAuditAnomalyUndo(HttpCallerGuard.Guarded);
    }
}

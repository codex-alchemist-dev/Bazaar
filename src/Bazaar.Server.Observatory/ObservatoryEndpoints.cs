using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Observatory;

/// <summary>
/// This module's HTTP routes (docs/design/23 Client views; docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). The component registers
/// it, so a switched-off Observatory maps nothing and the dashboard card and cost chip paths answer 404. Agent activity is visible to every
/// authenticated surface caller in v1 (doc 23 Q2), so the shared HTTP caller guard (bearer, rate bucket) is the gate.
/// </summary>
internal sealed class ObservatoryEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapCompanyObservatory(HttpCallerGuard.GuardAsync);
    }
}

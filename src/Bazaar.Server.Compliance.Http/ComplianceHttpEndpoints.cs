using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Compliance.Http;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class ComplianceHttpEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapCompliance((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id, principal.Kind)));
    }
}

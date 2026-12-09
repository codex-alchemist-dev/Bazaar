using Bazaar.Host.Endpoints;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class OwnerRecoveryHttpEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarOwnerRecoveryRoutes();
    }
}

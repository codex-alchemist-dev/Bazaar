using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.TalentPool.Http;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class TalentPoolHttpEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarTalentToolGrants(route => route.RequireBazaarAuth());
        routes.MapBazaarTalentLibrary(route => route.RequireBazaarAuth());
    }
}

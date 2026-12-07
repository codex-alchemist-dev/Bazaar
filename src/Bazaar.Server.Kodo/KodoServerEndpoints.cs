using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Kodo;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class KodoServerEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        Bazaar.Server.Kodo.KodoAccessGuard.MapBazaarKodoAuthorised(routes, async http =>
        {
            var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
            return new Bazaar.Server.Kodo.KodoAccessGuard.Authentication(principal?.Id, principal?.Kind, failure);
        });
    }
}

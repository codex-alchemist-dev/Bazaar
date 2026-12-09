using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.CredentialBroker.Grants;

/// <summary>This module's HTTP routes, mapped by the host through <see cref="IModuleEndpoints"/> (routes live in modules, not in the host).</summary>
internal sealed class GrantEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarCredentialGrantRoutes(HttpCallerGuard.Guarded);
    }
}

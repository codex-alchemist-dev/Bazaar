using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Host.Endpoints;

/// <summary>
/// The route-contribution port (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). A module, or its HTTP adapter component, implements
/// it in its own project and registers it from its own <c>AddServices</c>. A component that is switched off never registers it, so its
/// routes answer 404 and the host names no feature route type. The module guards its own routes with <c>HttpCallerGuard</c>.
/// </summary>
public interface IModuleEndpoints
{
    /// <summary>Maps this module's routes. Called once, after the host is built, for every registered contribution.</summary>
    /// <param name="routes">The host's route builder.</param>
    void MapEndpoints(IEndpointRouteBuilder routes);
}

/// <summary>Host-side loop over the registered contributions.</summary>
public static class ModuleEndpointsExtensions
{
    /// <summary>Maps every registered <see cref="IModuleEndpoints"/>, in registration order.</summary>
    /// <param name="app">The built host.</param>
    /// <returns>The same host.</returns>
    public static WebApplication MapBazaarModuleEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        foreach (var endpoints in app.Services.GetServices<IModuleEndpoints>())
        {
            endpoints.MapEndpoints(app);
        }

        return app;
    }
}

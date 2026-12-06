using Bazaar.Server.Mail.Delivery.Http;
using Bazaar.Server.Wire.Connection;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Maps route sets only while their component is enabled (BAZAAR-COMPONENTS.md section 3), so a server without the component answers 404.
/// </summary>
public static class MailRouteGates
{
    /// <summary>
    /// Maps the owner-only mail re-queue routes (doc 22) when the <c>mail-delivery-http</c> component is enabled; otherwise maps nothing.
    /// </summary>
    /// <returns><see langword="true"/> when the routes were mapped.</returns>
    public static bool MapBazaarMailDeliveryRequeueRoutesWhenEnabled(
        this IEndpointRouteBuilder routes,
        IConfiguration configuration,
        Func<HttpContext, Func<HttpContext, PrincipalRef, Task<IResult>>, Task<IResult>> guard)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(guard);
        if (!CdaxModuleRegistration.IsEnabled(configuration, MailDeliveryHttpComponent.ManifestDefinition))
        {
            return false;
        }

        routes.MapBazaarMailDeliveryRequeueRoutes(guard);
        return true;
    }
}

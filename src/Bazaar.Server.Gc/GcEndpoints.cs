using Bazaar.Host.Endpoints;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Consumers;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Provenance;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Gc.Refs;
using Bazaar.Server.Gc.Wire;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Gc;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class GcEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapGcMessageHistory((http, run) => HttpCallerGuard.Guarded(http, (h, principal) => run(h, principal.Id, principal.Kind)));
    }
}

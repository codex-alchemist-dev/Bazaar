using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.WorkLife.Reports;

/// <summary>This module's route. The component registers it, so a switched-off module maps nothing and the path answers 404. The shared HTTP caller guard is the gate.</summary>
internal sealed class ShiftCostEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapShiftCostReport(HttpCallerGuard.GuardAsync);
    }
}

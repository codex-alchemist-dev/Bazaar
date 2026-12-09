using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.PilotMetrics;

/// <summary>
/// This module's HTTP route. The report is owner-readable: the shared caller guard authenticates (bearer, rate bucket) and a caller
/// that is not the owner gets 403. A switched-off module maps nothing and the path answers 404.
/// </summary>
internal sealed class PilotMetricsEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapCompanyPilotMetrics(GuardOwnerAsync);
    }

    private static async ValueTask<IResult?> GuardOwnerAsync(HttpContext http)
    {
        var (principal, failure) = await HttpCallerGuard.AuthenticateAsync(http);
        if (failure is not null)
        {
            return failure;
        }

        return principal is { Kind: "owner" }
            ? null
            : Results.Text("""{"error":"owner_only"}""", "application/json", statusCode: StatusCodes.Status403Forbidden);
    }
}

using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.CompanyGrowth;

/// <summary>Maps the run-time growth routes. Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class CompanyGrowthEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarCompanyGrowth(route => route.RequireBazaarAuth());
    }
}

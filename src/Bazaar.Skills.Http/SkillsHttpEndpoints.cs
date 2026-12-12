using Bazaar.Host.Endpoints;
using Bazaar.Server.Http.Auth;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Skills.Http;

internal sealed class SkillsHttpEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarSkills(HttpCallerGuard.Guarded);
    }
}

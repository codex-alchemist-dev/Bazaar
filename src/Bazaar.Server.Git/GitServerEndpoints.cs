using Bazaar.Host.Endpoints;
using Bazaar.Server.Git.Forge;
using Bazaar.Server.Git.Health;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Git.Reads;
using Bazaar.Server.Git.RepositoryDirectory;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Git;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class GitServerEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarGitReads(route => route.RequireBazaarAuth());
        routes.MapBazaarGitMerge(route => route.RequireBazaarAuth());
    }
}

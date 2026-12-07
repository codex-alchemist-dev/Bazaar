using Bazaar.Host.Endpoints;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.GitHub.Events;
using Bazaar.Server.GitHub.Ingress;
using Bazaar.Server.GitHub.Issues;
using Bazaar.Server.GitHub.Pr;
using Bazaar.Server.GitHub.Processing;
using Bazaar.Server.GitHub.Tools;
using Bazaar.Server.GitHub.Webhooks;
using Bazaar.Server.GitHub.Wire;
using Bazaar.Server.GitHub.Workspace;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.GitHub;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class GitHubEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapBazaarGitHubRoutes(HttpCallerGuard.Guarded);
    }
}

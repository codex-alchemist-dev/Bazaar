using Bazaar.Host.Endpoints;
using Bazaar.Server.Community.Actions;
using Bazaar.Server.Community.Blocklist;
using Bazaar.Server.Community.Drafts;
using Bazaar.Server.Community.Gates;
using Bazaar.Server.Community.Http;
using Bazaar.Server.Community.Observatory;
using Bazaar.Server.Community.Policy;
using Bazaar.Server.Community.Profile;
using Bazaar.Server.Community.Quotas;
using Bazaar.Server.Community.Tools;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Bazaar.Server.Community;

/// <summary>This component's HTTP routes (docs/design/BAZAAR-COMPONENTS.md section 3.2, PROPOSED). Registered by the component, so a switched-off component maps nothing.</summary>
internal sealed class CommunityEndpoints : IModuleEndpoints
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapCommunityLog();
        routes.MapCommunityDraftDecision();
        routes.MapCommunityDraftReads();
    }
}

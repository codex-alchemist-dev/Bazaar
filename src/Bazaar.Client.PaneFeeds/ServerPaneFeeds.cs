using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.RyuseiFuda;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PaneFeeds;

/// <summary>
/// The pane feeds over the company server's read routes, one per pane kind that the server describes (doc 24 section 5 read routes,
/// doc 25 analytics, doc 28 start screen, doc 38 RyuseiFuda). A head calls <see cref="Create"/> once after the endpoint and the signed-in
/// credential are set, and opens every pane through <see cref="PaneModelFeeds.ResolveAsync"/>, so no pane starts with an empty model.
/// </summary>
public static class ServerPaneFeeds
{
    /// <summary>The route that answers the start-screen "since last seen" query (doc 28 section 1, doc 01 catch-up).</summary>
    public const string DashboardRoute = "dashboard/since-last-seen";

    /// <summary>Builds the feeds for <paramref name="endpoint"/>. Each reads the endpoint's credential at the moment of each request.</summary>
    /// <param name="endpoint">The company server the feeds read from.</param>
    /// <param name="deviceClass">The head's device class for the socket <c>hello</c>: <c>windows</c>, <c>linux</c> or <c>android</c>.</param>
    /// <param name="projectId">The project the Kanban board and Orrery schedule show, or null when none is chosen.</param>
    public static PaneModelFeeds Create(ServerEndpoint endpoint, string deviceClass, Guid? projectId = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var feeds = new PaneModelFeeds()
            .Add(HttpPaneModelFeed.Create(PaneKinds.Org, endpoint, HttpMethod.Post, "company/org", "{}"))
            .Add(HttpPaneModelFeed.Create(PaneKinds.Calendar, endpoint, HttpMethod.Post, "company/calendar", "{}"))
            .Add(HttpPaneModelFeed.Create(PaneKinds.InterruptStack, endpoint, HttpMethod.Post, "company/interrupts", "{}"))
            .Add(HttpPaneModelFeed.Create(PaneKinds.AgentAnalytics, endpoint, HttpMethod.Get, "analytics", modelMember: "model"))
            .Add(HttpPaneModelFeed.Create(PaneKinds.Constellation, endpoint, HttpMethod.Post, "constellation/graph", "{}"))
            .Add(HttpPaneModelFeed.Create(PaneKinds.Dashboard, endpoint, HttpMethod.Get, DashboardRoute));
        return RyuseiFudaPaneFeeds.Add(feeds, endpoint, deviceClass, projectId, (e, cursors, id, cls, build) => EndpointWireClient.Create(e, cursors, id, cls, build));
    }
}

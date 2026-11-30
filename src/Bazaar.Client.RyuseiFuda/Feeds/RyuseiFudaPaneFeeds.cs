using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Abstractions.Panes;
using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.RyuseiFuda.Feeds;

namespace Bazaar.Client.RyuseiFuda;

/// <summary>
/// Registers the RyuseiFuda pane feeds with a head's feeds. Kanban and the Orrery schedule are project-scoped on the wire, so their feeds
/// are registered only when a project is given; without one those panes open with their valid empty model. Roadmap and Workday have
/// no server route yet, so they never get a feed (see <see cref="RyuseiFudaEmptyModels"/>).
/// </summary>
public static class RyuseiFudaPaneFeeds
{
    /// <summary>Adds the RyuseiFuda feeds for <paramref name="endpoint"/>. Each connects only for the length of one read.</summary>
    /// <param name="feeds">The head's feeds to add to.</param>
    /// <param name="endpoint">The company server the feeds read from.</param>
    /// <param name="deviceClass">The device class sent in <c>hello</c>: <c>windows</c>, <c>linux</c> or <c>android</c>.</param>
    /// <param name="projectId">The project whose board and schedule the pane shows, or null when none is chosen.</param>
    /// <param name="createClient">Builds the wire client for one short read (the head installs its transport modules there).</param>
    public static PaneModelFeeds Add(PaneModelFeeds feeds, ServerEndpoint endpoint, string deviceClass, Guid? projectId, Func<ServerEndpoint, ICursorStore, string, string, string, WireClient> createClient)
    {
        ArgumentNullException.ThrowIfNull(feeds);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(createClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceClass);

        if (projectId is not { } project)
        {
            return feeds;
        }

        var session = new EndpointWireSession(endpoint, "pane-feeds-" + deviceClass, deviceClass, "bazaar-pane-feeds", createClient);
        return feeds
            .Add(new KanbanBoardPaneFeed(project, session))
            .Add(new TriggerSchedulePaneFeed(project, session));
    }
}

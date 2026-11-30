using System.Text.Json;
using Bazaar.Client.RyuseiFuda.Feeds;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PaneFeeds;

/// <summary>
/// The model a head opens a pane with when the server has none to give. The four RyuseiFuda panes get their valid empty shape, so
/// they show an empty state rather than their error view; every other kind keeps the bare <c>{}</c> it always had.
/// </summary>
public static class PaneEmptyModels
{
    /// <summary>The empty model for <paramref name="kind"/>.</summary>
    public static JsonElement For(string kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        return kind switch
        {
            PaneKinds.Kanban => RyuseiFudaEmptyModels.Kanban,
            PaneKinds.Roadmap => RyuseiFudaEmptyModels.Roadmap,
            PaneKinds.Workday => RyuseiFudaEmptyModels.Workday,
            PaneKinds.RyuseiSchedule => RyuseiFudaEmptyModels.RyuseiSchedule,
            _ => EmptyObject,
        };
    }

    private static JsonElement EmptyObject { get; } = JsonElement.Parse("{}");
}

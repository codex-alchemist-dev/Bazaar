using System.Text.Json;
using Bazaar.Client.RyuseiFuda.Feeds;
using Bazaar.Contracts.Panes;

namespace Bazaar.Client.PaneFeeds;

/// <summary>
/// The model a head opens a pane with when the server has none to give. The four RyuseiFuda panes get their valid empty shape, so
/// they show an empty state rather than their error view; the Dashboard gets no sections, the Vault search an unset vault so it opens as an empty search box; every other kind keeps the bare <c>{}</c> it always had.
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
            PaneKinds.Dashboard => DashboardEmpty,
            PaneKinds.VaultSearch => VaultEmpty,
            _ => EmptyObject,
        };
    }

    private static JsonElement DashboardEmpty { get; } = JsonElement.Parse("""{"sections":[]}""");

    private static JsonElement VaultEmpty { get; } = JsonElement.Parse("""{"vault":"00000000-0000-0000-0000-000000000000"}""");

    private static JsonElement EmptyObject { get; } = JsonElement.Parse("{}");
}

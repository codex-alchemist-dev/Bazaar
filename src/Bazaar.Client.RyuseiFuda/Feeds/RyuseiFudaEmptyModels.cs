using System.Text.Json;

namespace Bazaar.Client.RyuseiFuda.Feeds;

/// <summary>
/// The valid empty model of each RyuseiFuda pane (no rows, but the shape its view model reads). A head opens a pane with this
/// when the server has no data to give, so the pane shows its empty state instead of its error view.
/// </summary>
public static class RyuseiFudaEmptyModels
{
    /// <summary>Kanban: five columns, no cards (<c>KanbanPaneViewModel</c> reads <c>cards</c>).</summary>
    public static JsonElement Kanban { get; } = JsonElement.Parse("""{"cards":[]}""");

    /// <summary>Roadmap: no phases (<c>RoadmapPaneViewModel</c> reads <c>phases</c>).</summary>
    public static JsonElement Roadmap { get; } = JsonElement.Parse("""{"phases":[]}""");

    /// <summary>Workday: no owners (<c>WorkdayPaneViewModel</c> reads <c>owners</c>).</summary>
    public static JsonElement Workday { get; } = JsonElement.Parse("""{"owners":[]}""");

    /// <summary>Orrery schedule: no triggers (<c>RyuseiSchedulePaneViewModel</c> reads <c>triggers</c>).</summary>
    public static JsonElement RyuseiSchedule { get; } = JsonElement.Parse("""{"triggers":[]}""");
}

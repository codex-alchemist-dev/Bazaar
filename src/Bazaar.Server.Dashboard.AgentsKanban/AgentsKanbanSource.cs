using System.Globalization;

namespace Bazaar.Server.Dashboard.AgentsKanban;

/// <summary>The figures the "Agents and Kanban" section shows. A null figure means the module behind it is not installed.</summary>
public sealed record AgentsKanbanFigures(
    long? AgentsOnShift, long? AgentsResting, long? Ready, long? InProgress, long? Review, long? DoneSince, long? GuardTripsSince);

/// <summary>Reads <see cref="AgentsKanbanFigures"/> for the window starting at <paramref name="since"/>. The Postgres provider implements it.</summary>
public interface IAgentsKanbanReader
{
    Task<AgentsKanbanFigures> ReadAsync(DateTimeOffset since, CancellationToken ct);
}

/// <summary>
/// Section "Agents and Kanban" (id <see cref="DashboardSectionIds.AgentsKanban"/>), for any signed-in caller. Cards per column, agents on
/// shift and resting, and the cards done and loop-guard trips since the client's last-seen time (the last 24 hours when none is given).
/// </summary>
public sealed class AgentsKanbanSource(IAgentsKanbanReader? reader = null, TimeProvider? time = null) : IDashboardSectionSource
{
    public const string Title = "Agents and Kanban";

    /// <summary>The window used when the client sends no <c>since</c>.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromHours(24);

    public string SectionId => DashboardSectionIds.AgentsKanban;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (reader is null)
        {
            return null;
        }

        var from = since ?? (time ?? TimeProvider.System).GetUtcNow() - DefaultWindow;
        var f = await reader.ReadAsync(from, ct).ConfigureAwait(false);
        var items = new List<DashboardItem>();
        Add(items, "Agents on shift", f.AgentsOnShift);
        Add(items, "Agents resting", f.AgentsResting);
        Add(items, "Ready", f.Ready);
        Add(items, "In progress", f.InProgress);
        Add(items, "Review", f.Review);
        Add(items, "Done since last seen", f.DoneSince);
        Add(items, "Loop-guard trips since last seen", f.GuardTripsSince);
        return items.Count == 0 ? null : new DashboardSectionResult(Title, items);
    }

    private static void Add(List<DashboardItem> items, string label, long? value)
    {
        if (value is { } n)
        {
            items.Add(new DashboardItem(label, n.ToString(CultureInfo.InvariantCulture)));
        }
    }
}

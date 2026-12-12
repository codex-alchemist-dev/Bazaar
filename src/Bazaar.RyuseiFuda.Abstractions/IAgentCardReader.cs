using System.Globalization;
using System.Text;

namespace Bazaar.RyuseiFuda.Kanban;

/// <summary>One open card an agent owns (docs/design/12, "Own open cards" [PROPOSED]).</summary>
public sealed record AgentCard(
    Guid TaskId, string Title, TaskState State, Guid ProjectId, Guid OriginGcId, long Version, DateTimeOffset UpdatedAt);

/// <summary>
/// The read port for an agent's own open cards (Backlog, Ready, In progress or Review; Done and Withdrawn are not open), in the
/// order of <see cref="AgentCardsText.Order"/>. Implemented by the task service. It never writes.
/// </summary>
public interface IAgentCardReader
{
    /// <summary>The open cards whose owner is <paramref name="agentId"/>, at most <paramref name="limit"/>, in display order.</summary>
    Task<IReadOnlyList<AgentCard>> ListOpenAsync(Guid agentId, int limit, CancellationToken ct = default);
}

/// <summary>Ordering and wording of an agent's own-cards list, shared by every module that shows it.</summary>
public static class AgentCardsText
{
    /// <summary>In progress first, then Review, Ready, Backlog; inside a column the card updated longest ago first; ties by id.</summary>
    public static IReadOnlyList<AgentCard> Order(IEnumerable<AgentCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return [.. cards.OrderBy(c => Rank(c.State)).ThenBy(c => c.UpdatedAt).ThenBy(c => c.TaskId)];
    }

    /// <summary>The wire name of a column (<c>in_progress</c> and so on).</summary>
    public static string StateName(TaskState state) => state switch
    {
        TaskState.Backlog => "backlog",
        TaskState.Ready => "ready",
        TaskState.InProgress => "in_progress",
        TaskState.Review => "review",
        TaskState.Done => "done",
        _ => "withdrawn",
    };

    /// <summary>One line per card, then a "more" line when <paramref name="truncated"/>. Returns null for no cards.</summary>
    public static string? Format(IReadOnlyList<AgentCard> cards, bool truncated)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder("Your open cards (call kanban.list_mine for the full list):");
        foreach (var c in cards)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n- {c.TaskId:D} \"{c.Title}\" ({StateName(c.State)}, project {c.ProjectId:D}, GC {c.OriginGcId:D})");
        }

        if (truncated)
        {
            sb.Append("\n- and more.");
        }

        return sb.ToString();
    }

    private static int Rank(TaskState s) => s switch
    {
        TaskState.InProgress => 0,
        TaskState.Review => 1,
        TaskState.Ready => 2,
        _ => 3,
    };
}

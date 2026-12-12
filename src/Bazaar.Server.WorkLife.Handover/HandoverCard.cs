using Bazaar.RyuseiFuda.Kanban;

namespace Bazaar.Server.WorkLife.Handover;

/// <summary>One open card the agent owns, as a note or plan needs it.</summary>
/// <param name="Id">The task id.</param>
/// <param name="Title">The card title: board text, written by owners and agents.</param>
/// <param name="State">The column. Only Backlog, Ready, In progress and Review are open.</param>
/// <param name="OriginGcId">The GC the card was asked for in.</param>
/// <param name="UpdatedAt">When the card last changed.</param>
/// <param name="OpenBlockerTitles">Titles of the cards that still block this one (not Done or Withdrawn).</param>
public sealed record HandoverCard(
    Guid Id,
    string Title,
    TaskState State,
    Guid OriginGcId,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> OpenBlockerTitles);

/// <summary>Reads the open cards of one agent. Doc 12 "Own open cards" names the later reader (<c>IAgentCardReader</c>); this port stands in until it merges.</summary>
public interface IHandoverCardSource
{
    /// <summary>The agent's open cards, unordered.</summary>
    Task<IReadOnlyList<HandoverCard>> ListOpenAsync(Guid agentId, CancellationToken ct);
}

/// <summary>The order of doc 12 "Own open cards": In progress, Review, Ready, Backlog; inside a column the longest-updated first; then id.</summary>
public static class HandoverCardOrder
{
    /// <summary>Sorts the cards.</summary>
    public static IReadOnlyList<HandoverCard> Sort(IEnumerable<HandoverCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        return [.. cards.OrderBy(c => Rank(c.State)).ThenBy(c => c.UpdatedAt).ThenBy(c => c.Id)];
    }

    private static int Rank(TaskState state) => state switch
    {
        TaskState.InProgress => 0,
        TaskState.Review => 1,
        TaskState.Ready => 2,
        TaskState.Backlog => 3,
        _ => 4,
    };
}

using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns.Start;

namespace Bazaar.RyuseiFuda.OwnCards;

/// <summary>
/// The card an agent holds In progress, from the same own-cards read the context section uses (docs/design/12, "Own open cards"). It names the card so a turn
/// woken for another reason still gets the card's task session and worktree (doc 06, "Wake model"). The list is in display order, so the In progress card
/// updated longest ago comes first.
/// </summary>
public sealed class OwnCardsActiveTaskSource(IAgentCardReader cards) : IActiveTaskSource
{
    /// <inheritdoc />
    public async Task<ActiveTask?> ActiveTaskAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var open = await cards.ListOpenAsync(agentId, 8, cancellationToken).ConfigureAwait(false);
        return open.FirstOrDefault(c => c.State == TaskState.InProgress) is { } card ? new ActiveTask(card.TaskId, card.OriginGcId) : null;
    }
}
